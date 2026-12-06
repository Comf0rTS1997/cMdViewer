using System.Globalization;
using System.IO;
using System.Windows.Input;
using cMdViewer.Core.Documents;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

public sealed partial class MainViewModel
{
    private const int MaxReportedTextLength = 300;
    private const char FragmentSeparator = '#';
    private const char NullCharacter = '\0';
    private const string Ellipsis = "…";
    private const string ScriptErrorPrefix = "The reading view reported an error: ";
    private const string BadLinkPrefix = "Can't open link: ";
    private const string ViewRestartedFormat = "The reading view stopped unexpectedly ({0}) and was restarted.";
    private const string ViewClosedFormat = "The reading view closed unexpectedly ({0}). Restart " + AppIdentity.Name + " to keep reading.";

    private bool isSyncingHeading;

    /// <summary>Raised with a page shortcut this tab does not own, such as closing or switching tabs.</summary>
    public event EventHandler<string>? WindowShortcutInvoked;

    private Dictionary<string, ICommand> CreateShortcuts() => new(StringComparer.Ordinal)
    {
        ["open"] = OpenFileCommand,
        ["find"] = ShowFindCommand,
        ["print"] = PrintCommand,
        ["toggleEdit"] = ToggleEditCommand,
        ["save"] = SaveCommand,
        ["toggleOutline"] = ToggleOutlineCommand,
        ["settings"] = OpenSettingsCommand,
        ["zoomIn"] = ZoomInCommand,
        ["zoomOut"] = ZoomOutCommand,
        ["zoomReset"] = ZoomResetCommand,
        ["reload"] = ReloadCommand,
        ["back"] = BackCommand,
        ["forward"] = ForwardCommand,
        ["escape"] = CloseFindCommand,
    };

    private void SubscribeSurface()
    {
        surface.ActiveHeadingChanged += OnActiveHeadingChanged;
        surface.ZoomStepRequested += OnZoomStepRequested;
        surface.ShortcutInvoked += OnShortcutInvoked;
        surface.LinkActivated += OnLinkActivated;
        surface.FilesDropped += OnFilesDropped;
        surface.ScriptFailed += OnScriptFailed;
        surface.FindStateChanged += OnFindStateChanged;
        surface.ImageSaveRequested += OnImageSaveRequested;
        surface.ProcessFailed += OnSurfaceProcessFailed;
        surface.ChunksRequested += OnChunksRequested;
        surface.AnchorMissing += OnAnchorMissing;
        surface.ChunkFindCountReported += OnChunkFindCountReported;
    }

    private void UnsubscribeSurface()
    {
        surface.ActiveHeadingChanged -= OnActiveHeadingChanged;
        surface.ZoomStepRequested -= OnZoomStepRequested;
        surface.ShortcutInvoked -= OnShortcutInvoked;
        surface.LinkActivated -= OnLinkActivated;
        surface.FilesDropped -= OnFilesDropped;
        surface.ScriptFailed -= OnScriptFailed;
        surface.FindStateChanged -= OnFindStateChanged;
        surface.ImageSaveRequested -= OnImageSaveRequested;
        surface.ProcessFailed -= OnSurfaceProcessFailed;
        surface.ChunksRequested -= OnChunksRequested;
        surface.AnchorMissing -= OnAnchorMissing;
        surface.ChunkFindCountReported -= OnChunkFindCountReported;
    }

    /// <summary>Scroll-spy selection must not scroll the page back to the heading it just reported.</summary>
    private void OnActiveHeadingChanged(object? sender, string? id)
    {
        isSyncingHeading = true;
        try
        {
            SelectedHeading = id is not null && outlineById.TryGetValue(id, out var item) ? item : null;
        }
        finally
        {
            isSyncingHeading = false;
        }
    }

    partial void OnSelectedHeadingChanged(OutlineItem? value)
    {
        if (isSyncingHeading || value is null)
        {
            return;
        }

        if (editor is not null && value.Line >= 0)
        {
            editor.ScrollToLine(value.Line);
        }

        // A heading in a chunk the page does not hold has no element to scroll to, so the page is told which chunk to load first.
        if (windowed is { } session && session.Document.TryFindChunk(value.Id, out var chunk))
        {
            surface.ScrollToChunkHeading(session.Generation, chunk, value.Id);
            return;
        }

        surface.ScrollToHeading(value.Id);
    }

    private void OnZoomStepRequested(object? sender, int direction) => StepZoom(direction);

    private void OnShortcutInvoked(object? sender, string name)
    {
        if (!shortcuts.TryGetValue(name, out var command))
        {
            WindowShortcutInvoked?.Invoke(this, name);
            return;
        }

        if (!command.CanExecute(null))
        {
            return;
        }

        command.Execute(null);
    }

    private void OnFilesDropped(object? sender, IReadOnlyList<string> paths) => OpenDropped(paths);

    private void OnScriptFailed(object? sender, string message) => ErrorMessage = ScriptErrorPrefix + Truncate(message);

    private void OnSurfaceProcessFailed(object? sender, SurfaceProcessFailure failure)
    {
        if (failure.IsReloading && IsEditing)
        {
            // The text being edited is not on disk, so the restarted page gets it from the editor.
            SchedulePreview(TimeSpan.Zero);
        }
        else if (failure.IsReloading && DocumentPath is not null)
        {
            // OpenAsync reports its own failures, so the task can be dropped safely.
            _ = OpenAsync(DocumentPath, null, HistoryMove.None, true);
        }
        else if (!failure.IsReloading)
        {
            // The surface will never report this load finished, so it is dropped here instead of spinning forever.
            CancelLoad();
            ReleaseWindowed();
            IsLoading = false;
        }

        // Set after the reload starts, because starting a load clears the error bar.
        var format = failure.IsReloading ? ViewRestartedFormat : ViewClosedFormat;
        ErrorMessage = string.Format(CultureInfo.CurrentCulture, format, failure.Kind);
    }

    private void ReportViewClosed(SurfaceClosedException closed) =>
        ErrorMessage = string.Format(CultureInfo.CurrentCulture, ViewClosedFormat, closed.Kind);

    /// <summary>Only Markdown files open in-app and only web or mail links leave it; nothing else is ever executed.</summary>
    private void OnLinkActivated(object? sender, string href)
    {
        var (target, fragment) = SplitFragment(href);
        if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            OpenExternalLink(uri, href);
            return;
        }

        // The share check comes before the existence check, which would already contact a foreign server.
        var path = ResolveLocalPath(target);
        if (path is null || !MainLinkTargets.MayProbe(path, DocumentPath) || !DocumentFileTypes.IsMarkdown(path) || !files.FileExists(path))
        {
            ReportBadLink(href);
            return;
        }

        OpenLinkedDocument(path, fragment);
    }

    private void OpenExternalLink(Uri uri, string href)
    {
        if (launcher.TryOpenUri(uri))
        {
            return;
        }

        ReportBadLink(href);
    }

    private void OpenLinkedDocument(string path, string? fragment)
    {
        if (fragment is not null && string.Equals(path, DocumentPath, StringComparison.OrdinalIgnoreCase))
        {
            surface.ScrollToHeading(fragment);
            return;
        }

        // OpenAsync reports its own failures, so the task can be dropped safely.
        _ = OpenAsync(path, fragment, HistoryMove.Visit, false);
    }

    private string? ResolveLocalPath(string target)
    {
        if (DocumentPath is null || target.Length == 0)
        {
            return null;
        }

        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            return uri.IsFile ? uri.LocalPath : null;
        }

        var relative = Uri.UnescapeDataString(target).Replace('/', Path.DirectorySeparatorChar);
        var directory = Path.GetDirectoryName(DocumentPath);
        if (directory is null || relative.Contains(NullCharacter))
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(directory, relative));
    }

    private void ReportBadLink(string href) => ErrorMessage = BadLinkPrefix + Truncate(href);

    private static (string Target, string? Fragment) SplitFragment(string href)
    {
        var index = href.IndexOf(FragmentSeparator);
        if (index < 0)
        {
            return (href, null);
        }

        var fragment = Uri.UnescapeDataString(href[(index + 1)..]);
        return (href[..index], fragment.Length == 0 ? null : fragment);
    }

    private static string Truncate(string text) =>
        text.Length <= MaxReportedTextLength ? text : string.Concat(text.AsSpan(0, MaxReportedTextLength), Ellipsis);
}
