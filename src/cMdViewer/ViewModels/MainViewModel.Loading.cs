using System.Globalization;
using System.IO;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

public sealed partial class MainViewModel
{
    private const string StatusSeparator = " · ";
    private const string NoDroppedFileMessage = "None of the dropped items is a file that can be opened.";
    private const string MissingFileReason = "The file could not be found.";
    private const char LineBreak = '\n';
    private const double CompleteProgress = 1;

    // Every change reaches the progress bar, so steps too small to show are skipped.
    private const double ProgressStep = 0.001;

    private readonly Dictionary<string, OutlineItem> outlineById = new(StringComparer.Ordinal);
    private readonly OutlineBatch pendingOutline = new();
    private CancellationTokenSource? loadCancellation;
    private string? loadingPath;
    private DocumentWatcher? watcher;
    private string? watchedPath;

    /// <summary>How a load moves the back/forward history once its file has been read.</summary>
    private enum HistoryMove
    {
        None,
        Visit,
        Back,
        Forward,
    }

    /// <summary>Asks the hosting window to open documents the user picked, recalled or dropped.</summary>
    public event EventHandler<IReadOnlyList<string>>? OpenRequested;

    public Task OpenPathAsync(string path) => OpenAsync(path, null, HistoryMove.Visit, false);

    /// <summary>True when this tab shows the document or is loading it.</summary>
    public bool Shows(string path) =>
        string.Equals(DocumentPath, path, StringComparison.OrdinalIgnoreCase)
        || string.Equals(loadingPath, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Completes at once, because the dropped files are handed to <see cref="OpenRequested"/> rather than loaded here.</summary>
    public Task OpenDroppedAsync(IReadOnlyList<string> paths)
    {
        OpenDropped(paths);
        return Task.CompletedTask;
    }

    private void OpenDropped(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(files.FileExists).ToArray();
        if (existing.Length == 0)
        {
            ErrorMessage = NoDroppedFileMessage;
            return;
        }

        RequestOpen(existing);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenFileAsync()
    {
        var path = await ShowModalAsync(dialogs.PickMarkdownFile);
        if (path is null)
        {
            return;
        }

        RequestOpen([path]);
    }

    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        // A missing file would only open a window or tab to say so, so the error stays in this tab.
        if (!files.FileExists(path))
        {
            settings.Update(current => current.WithoutRecentFile(path));
            ShowOpenFailure(path, MissingFileReason);
            return;
        }

        RequestOpen([path]);
    }

    private void RequestOpen(IReadOnlyList<string> paths) => OpenRequested?.Invoke(this, paths);

    [RelayCommand(CanExecute = nameof(HasDocument), AllowConcurrentExecutions = true)]
    private Task ReloadAsync()
    {
        if (DocumentPath is not { } path)
        {
            return Task.CompletedTask;
        }

        return editor is { } current ? ReloadEditorByRequestAsync(current, path) : OpenAsync(path, null, HistoryMove.None, true);
    }

    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private Task BackAsync() => NavigateAsync(history.BackTarget, HistoryMove.Back);

    [RelayCommand(CanExecute = nameof(CanGoForward), AllowConcurrentExecutions = true)]
    private Task ForwardAsync() => NavigateAsync(history.ForwardTarget, HistoryMove.Forward);

    private bool CanGoBack() => history.CanGoBack;

    private bool CanGoForward() => history.CanGoForward;

    private Task NavigateAsync(string? path, HistoryMove move) => path is null ? Task.CompletedTask : OpenAsync(path, null, move, false);

    private void NotifyHistoryChanged()
    {
        BackCommand.NotifyCanExecuteChanged();
        ForwardCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Document and history state change only after a successful read, so a failed load leaves the current view intact.</summary>
    private async Task OpenAsync(string path, string? fragment, HistoryMove move, bool keepPosition)
    {
        if (isDisposed)
        {
            return;
        }

        // Only a move to another document leaves the editor; a reload of the same one keeps it.
        if (IsEditing && !keepPosition && !await LeaveEditForNavigationAsync())
        {
            return;
        }

        AppStartupTrace.MarkTab(AppStartupTrace.OpenBegin, surface, AppStartupTrace.PathLengthDetail, path.Length);
        var cancellation = BeginLoad(path);
        var token = cancellation.Token;
        try
        {
            var source = await reader.ReadAsync(path, token);
            AppStartupTrace.MarkTab(AppStartupTrace.ReadDone, surface, AppStartupTrace.BytesDetail, source.SizeInBytes);
            token.ThrowIfCancellationRequested();
            if (source.Text.Length > windowedPolicy.ThresholdChars)
            {
                await ShowWindowedAsync(source, move, keepPosition, token);
                RevealDocument(fragment, keepPosition);
                return;
            }

            await using var sections = StartRendering(source.Text, token);
            ApplyDocument(source, move, null);
            await ShowAsync(source.Path, keepPosition, sections, token);
            RevealDocument(fragment, keepPosition);
            await ApplyDefaultViewAsync(source, keepPosition, token);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // A newer load superseded this one and owns the view and the error bar, whatever this one failed with.
            return;
        }
        catch (Exception exception)
        {
            // User-operation boundary: every failure is shown to the user rather than lost in a dropped task.
            ReportOpenFailure(path, exception);
        }
        finally
        {
            // Before IsLoading ends, so a document with headings never shows the empty-outline note; whatever is held belongs to the current document.
            FlushOutline();
            EndLoad(cancellation);
        }
    }

    /// <summary>A document the user opens starts in the view the settings name; a reload keeps whichever view the tab is in.</summary>
    private async Task ApplyDefaultViewAsync(DocumentSource source, bool keepPosition, CancellationToken token)
    {
        if (keepPosition || IsEditing || settings.Current.DefaultViewMode != DocumentViewMode.Edit)
        {
            return;
        }

        try
        {
            await AttachEditorAsync(source, token);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            // The document is open and fine; only its editor failed, which is not an open failure.
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, EditFailedFormat, Path.GetFileName(source.Path), exception.Message);
        }
    }

    private CancellationTokenSource BeginLoad(string path)
    {
        CancelLoad();
        CancelEditLoad();
        loadCancellation = new CancellationTokenSource();
        loadingPath = path;
        ErrorMessage = null;
        IsLoading = true;
        LoadProgress = 0;
        return loadCancellation;
    }

    private void EndLoad(CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(cancellation, loadCancellation))
        {
            return;
        }

        loadingPath = null;
        IsLoading = false;
    }

    /// <summary>Detaches the load before cancelling so its continuations, which may run inline, see it is no longer current.</summary>
    private void CancelLoad()
    {
        var previous = loadCancellation;
        if (previous is null)
        {
            return;
        }

        loadCancellation = null;
        loadingPath = null;
        previous.Cancel();
        previous.Dispose();
    }

    private void ApplyDocument(DocumentSource source, HistoryMove move, MainWindowedSession? session)
    {
        // Before the outline is cleared, so the document being replaced can no longer add to it.
        AttachWindowed(session);
        DocumentPath = source.Path;
        readingStatus = FormatStatus(source, session is not null);
        StatusDetails = readingStatus;
        ClearOutline();
        MoveHistory(source.Path, move);
        settings.Update(current => current.WithRecentFile(source.Path));
        WatchDocument(source.Path);
        NotifyHistoryChanged();
    }

    private void MoveHistory(string path, HistoryMove move)
    {
        switch (move)
        {
            case HistoryMove.Visit:
                history.Visit(path);
                break;
            case HistoryMove.Back:
                history.GoBack();
                break;
            case HistoryMove.Forward:
                history.GoForward();
                break;
        }
    }

    private static string FormatStatus(DocumentSource source, bool isWindowed) =>
        FormatStatus(source.EncodingName, source.SizeInBytes, source.Text.AsSpan().Count(LineBreak) + 1, isWindowed);

    private static string FormatStatus(string encodingName, long sizeInBytes, int lines, bool isWindowed)
    {
        var details = string.Join(StatusSeparator, encodingName, FileSizeFormatter.Format(sizeInBytes), FormatLines(lines));
        return isWindowed ? string.Join(StatusSeparator, details, LargeFileStatus) : details;
    }

    private static string FormatLines(int lines) => $"{lines:N0} lines";

    /// <summary>Rendering starts before the surface is asked to show anything, so the first sections are ready while its page still loads.</summary>
    private SectionStream<MarkdownSection> StartRendering(string text, CancellationToken token) =>
        SectionStreamer.Start(TraceProduced(renderer.Render(text, token)), token);

    private IEnumerable<MarkdownSection> TraceProduced(IEnumerable<MarkdownSection> sections)
    {
        foreach (var section in sections)
        {
            AppStartupTrace.MarkTabOnce(AppStartupTrace.FirstSectionProduced, surface);
            yield return section;
        }
    }

    private Task ShowAsync(string path, bool keepPosition, IAsyncEnumerable<MarkdownSection> sections, CancellationToken token) =>
        surface.ShowDocumentAsync(path, keepPosition, sections, section => OnSectionShown(section, token), token);

    private void OnSectionShown(MarkdownSection section, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        PublishProgress(section.Progress);
        foreach (var heading in section.Headings)
        {
            pendingOutline.Add(heading);
        }

        if (pendingOutline.IsDue)
        {
            FlushOutline();
        }
    }

    private void PublishProgress(double progress)
    {
        if (progress >= CompleteProgress || progress - LoadProgress >= ProgressStep)
        {
            LoadProgress = progress;
        }
    }

    /// <summary>The id map only holds items that are in the list, so a heading the page reports before its batch is flushed selects nothing.</summary>
    private void FlushOutline()
    {
        foreach (var item in pendingOutline.Take())
        {
            Outline.Add(item);
            outlineById.TryAdd(item.Id, item);
        }
    }

    private void ClearOutline()
    {
        SelectedHeading = null;
        pendingOutline.Clear();
        Outline.Clear();
        outlineById.Clear();
    }

    /// <summary>Background reloads keep keyboard focus where the user left it.</summary>
    private void RevealDocument(string? fragment, bool keepPosition)
    {
        if (!string.IsNullOrEmpty(fragment))
        {
            surface.ScrollToHeading(fragment);
        }

        if (!keepPosition)
        {
            surface.Focus();
        }
    }

    private void ReportOpenFailure(string path, Exception exception)
    {
        // The file is fine; the reading view is what can no longer show anything.
        if (exception is SurfaceClosedException closed)
        {
            ReportViewClosed(closed);
            return;
        }

        if (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            settings.Update(current => current.WithoutRecentFile(path));
        }

        ShowOpenFailure(path, exception.Message);
    }

    private void ShowOpenFailure(string path, string reason) => ErrorMessage = $"Could not open \"{Path.GetFileName(path)}\": {reason}";

    private void WatchDocument(string path)
    {
        if (string.Equals(watchedPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        StopWatching();
        watcher = new DocumentWatcher(path);
        watcher.Changed += OnDocumentChanged;
        watchedPath = path;
    }

    private void StopWatching()
    {
        if (watcher is null)
        {
            return;
        }

        watcher.Changed -= OnDocumentChanged;
        watcher.Dispose();
        watcher = null;
        watchedPath = null;
    }

    private void OnDocumentChanged(object? sender, EventArgs e) => ui.Run(() => ReloadChangedDocument(sender));

    private void ReloadChangedDocument(object? sender)
    {
        // A change queued by a watcher that has since been replaced belongs to a document no longer shown.
        if (!ReferenceEquals(sender, watcher) || DocumentPath is null)
        {
            return;
        }

        if (editor is { } current)
        {
            // OpenAsync would replace the text being edited, so the editor decides what the change means.
            _ = ReloadEditedDocumentAsync(current, DocumentPath, false);
            return;
        }

        // Reloading now would cancel the open of another document that the user asked for.
        if (loadingPath is not null && !string.Equals(loadingPath, DocumentPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // OpenAsync reports its own failures, so the task can be dropped safely.
        _ = OpenAsync(DocumentPath, null, HistoryMove.None, true);
    }
}
