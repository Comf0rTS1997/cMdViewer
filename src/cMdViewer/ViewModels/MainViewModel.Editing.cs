using System.Globalization;
using System.IO;
using System.Text;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

/// <summary>Editing a document beside its reading view: the editor's life, saving, and what happens to unsaved edits.</summary>
public sealed partial class MainViewModel
{
    private const string LargeFileReadOnlyMessage = "A very large file opens for reading only.";
    private const string TooLargeToEditFormat = "\"{0}\" has more than {1:N0} characters, which is more than can be edited. It opens for reading only.";
    private const string CannotSaveBackFormat = "\"{0}\" has bytes that are not valid {1}, so it opens for reading only; saving it would change them.";
    private const string EditFailedFormat = "Could not edit \"{0}\": {1}";
    private const string SaveFailedFormat = "Could not save \"{0}\": {1}";
    private const string DirtyMarker = "*";
    private const string ModifiedStatus = "modified";
    private const double EditorFontScale = 0.875;
    private const int ArgbAlphaShift = 24;
    private const int ArgbRedShift = 16;
    private const int ArgbGreenShift = 8;

    private readonly SemaphoreSlim saveGate = new(1, 1);
    private IMarkdownEditor? editor;
    private CancellationTokenSource? editLoadCancellation;
    private Encoding documentEncoding = DocumentEncodings.Utf8;
    private string readingStatus = string.Empty;
    private long savedSizeInBytes;
    private IDocumentText? lastSaved;
    private bool isResolvingUnsaved;

    /// <summary>What was decided about unsaved edits.</summary>
    private enum UnsavedOutcome
    {
        Cancelled,
        Clean,
        Saved,
        Discarded,
    }

    /// <summary>True while the document shows beside its editor.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditToolTip))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsEditing { get; private set; }

    /// <summary>True while the editor holds changes that are not saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(DocumentTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsDirty { get; private set; }

    /// <summary>The editor of this tab; it exists only while the tab edits, so nothing of it is held while the tab reads.</summary>
    [ObservableProperty]
    public partial IMarkdownEditor? Editor { get; private set; }

    public string EditToolTip => IsEditing ? "Close the editor (Ctrl+E)" : "Edit side by side (Ctrl+E)";

    public bool HasUnsavedChanges => IsDirty;

    /// <summary>Resolves the unsaved edits before the tab or window closes; false when the user cancelled the close.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!IsDirty)
        {
            return true;
        }

        var outcome = await ResolveUnsavedChangesAsync();
        if (outcome == UnsavedOutcome.Discarded)
        {
            // What was thrown away must not ask again when the window it was in closes too, nor stay in the reading view if the close is called off.
            DiscardEdits();
        }

        return outcome != UnsavedOutcome.Cancelled;
    }

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private Task ToggleEditAsync() => IsEditing ? LeaveEditAsync() : EnterEditAsync();

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync() => await SaveCoreAsync();

    private bool CanSave() => IsEditing && IsDirty;

    private async Task EnterEditAsync()
    {
        if (DocumentPath is not { } path || IsLoading)
        {
            return;
        }

        if (IsWindowed)
        {
            ErrorMessage = LargeFileReadOnlyMessage;
            return;
        }

        var cancellation = BeginEditLoad();
        var token = cancellation.Token;
        try
        {
            await AttachEditorAsync(await reader.ReadAsync(path, token), token);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // A newer document or a second toggle superseded this one.
            return;
        }
        catch (Exception exception)
        {
            // User-operation boundary: whatever stops the editor from opening is shown instead of lost in a dropped task.
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, EditFailedFormat, Path.GetFileName(path), exception.Message);
        }
        finally
        {
            EndEditLoad(cancellation);
        }
    }

    /// <summary>Opens the editor on a document already read; a document that is too large to edit stays in the reading view.</summary>
    private async Task AttachEditorAsync(DocumentSource source, CancellationToken token)
    {
        if (!source.CanSaveBack)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, CannotSaveBackFormat, Path.GetFileName(source.Path), source.EncodingName);
            return;
        }

        if (source.Text.Length > EditorLimits.MaxEditableChars)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, TooLargeToEditFormat, Path.GetFileName(source.Path), EditorLimits.MaxEditableChars);
            return;
        }

        var created = editing.Editors.Create();
        try
        {
            await created.LoadAsync(source.Text, token);
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            created.Dispose();
            throw;
        }

        StartEditing(created, source);
    }

    private void StartEditing(IMarkdownEditor created, DocumentSource source)
    {
        editor = created;
        documentEncoding = source.Encoding;
        savedSizeInBytes = source.SizeInBytes;
        previewRevision = created.Revision;
        created.ShowLineNumbers = settings.Current.ShowLineNumbers;
        created.ApplyAppearance(CreateEditorAppearance());
        SyncEditorSearch();
        created.TextChanged += OnEditorTextChanged;
        created.ModifiedChanged += OnEditorModifiedChanged;
        created.FirstVisibleLineChanged += OnEditorFirstVisibleLineChanged;
        created.ZoomStepRequested += OnEditorZoomStepRequested;
        created.FilesDropped += OnEditorFilesDropped;
        IsDirty = false;
        Editor = created;
        IsEditing = true;
        RefreshEditStatus();
        _ = RevealEditorAsync(created);
    }

    /// <summary>The view puts the editor into the window when it sees the property change, so scrolling and focus wait for that layout pass.</summary>
    private async Task RevealEditorAsync(IMarkdownEditor target)
    {
        await ui.YieldAsync();
        if (!ReferenceEquals(editor, target))
        {
            return;
        }

        if (SelectedHeading is { Line: >= 0 } heading)
        {
            target.ScrollToLine(heading.Line);
        }

        target.Focus();
    }

    private async Task LeaveEditAsync()
    {
        var outcome = IsDirty ? await ResolveUnsavedChangesAsync() : UnsavedOutcome.Clean;
        if (outcome == UnsavedOutcome.Cancelled)
        {
            return;
        }

        // The last keystrokes may still be waiting out the preview delay, and the reading view has to show them.
        if (outcome != UnsavedOutcome.Discarded)
        {
            await FlushPreviewAsync();
        }

        if (outcome == UnsavedOutcome.Discarded)
        {
            DiscardEdits();
            return;
        }

        StopEditing();
    }

    /// <summary>Closes the editor and shows the file as it is on disk again, since the reading view was showing the edits.</summary>
    private void DiscardEdits()
    {
        StopEditing();
        if (DocumentPath is { } path)
        {
            // OpenAsync reports its own failures, so the task can be dropped safely.
            _ = OpenAsync(path, null, HistoryMove.None, true);
        }
    }

    /// <summary>Leaves the editor before the tab goes to another document; false when the user cancelled.</summary>
    private async Task<bool> LeaveEditForNavigationAsync()
    {
        var outcome = IsDirty ? await ResolveUnsavedChangesAsync() : UnsavedOutcome.Clean;
        if (outcome == UnsavedOutcome.Cancelled)
        {
            return false;
        }

        StopEditing();
        return true;
    }

    private void StopEditing()
    {
        CancelEditLoad();
        CancelPreview();
        lastSaved = null;
        editReloadGeneration++;
        var current = editor;
        editor = null;
        if (current is not null)
        {
            current.TextChanged -= OnEditorTextChanged;
            current.ModifiedChanged -= OnEditorModifiedChanged;
            current.FirstVisibleLineChanged -= OnEditorFirstVisibleLineChanged;
            current.ZoomStepRequested -= OnEditorZoomStepRequested;
            current.FilesDropped -= OnEditorFilesDropped;
        }

        // The view lets go of the editor's control when the property clears, and only then is it disposed.
        Editor = null;
        IsEditing = false;
        IsDirty = false;
        StatusDetails = readingStatus;
        current?.Dispose();
    }

    private async Task<UnsavedOutcome> ResolveUnsavedChangesAsync()
    {
        // A second close or move while the first one is still saving would ask the same question again.
        if (isResolvingUnsaved)
        {
            return UnsavedOutcome.Cancelled;
        }

        isResolvingUnsaved = true;
        try
        {
            var name = Path.GetFileName(DocumentPath) ?? string.Empty;
            var choice = await ShowModalAsync(() => editing.Prompt.AskSave(name));
            return choice switch
            {
                UnsavedChangesChoice.Save => await SaveCoreAsync() && !IsDirty ? UnsavedOutcome.Saved : UnsavedOutcome.Cancelled,
                UnsavedChangesChoice.Discard => UnsavedOutcome.Discarded,
                _ => UnsavedOutcome.Cancelled,
            };
        }
        finally
        {
            isResolvingUnsaved = false;
        }
    }

    /// <summary>Writes the editor's text to the file; false, with the reason shown, when it could not be written.</summary>
    private async Task<bool> SaveCoreAsync()
    {
        if (editor is not { } current || DocumentPath is not { } path)
        {
            return true;
        }

        await saveGate.WaitAsync();
        try
        {
            var revision = current.Revision;
            var snapshot = current.CreateSnapshot();
            var result = await editing.Writer.WriteAsync(path, snapshot, documentEncoding, CancellationToken.None);

            // The tab moved on to another document while the file was written; that document has its own encoding and state.
            if (!ReferenceEquals(editor, current))
            {
                return true;
            }

            lastSaved = snapshot;
            documentEncoding = result.Encoding;
            savedSizeInBytes = result.SizeInBytes;

            // Typing while the write ran leaves the editor ahead of the file, so it stays modified.
            if (ReferenceEquals(editor, current) && current.Revision == revision)
            {
                current.MarkSaved();
            }

            readingStatus = FormatStatus(result.EncodingName, result.SizeInBytes, current.LineCount, false);
            RefreshEditStatus();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, SaveFailedFormat, Path.GetFileName(path), exception.Message);
            return false;
        }
        finally
        {
            saveGate.Release();
        }
    }

    private void OnEditorModifiedChanged(object? sender, EventArgs e)
    {
        IsDirty = editor?.IsModified ?? false;
        RefreshEditStatus();
    }

    private void OnEditorZoomStepRequested(object? sender, int direction) => StepZoom(direction);

    private void OnEditorFilesDropped(object? sender, IReadOnlyList<string> paths) => OpenDropped(paths);

    private void RefreshEditStatus()
    {
        if (editor is not { } current)
        {
            return;
        }

        var name = DocumentEncodings.NameOf(documentEncoding);
        StatusDetails = IsDirty
            ? string.Join(StatusSeparator, name, FormatLines(current.LineCount), ModifiedStatus)
            : FormatStatus(name, savedSizeInBytes, current.LineCount, false);
    }

    private void CancelEditLoad()
    {
        var previous = editLoadCancellation;
        if (previous is null)
        {
            return;
        }

        editLoadCancellation = null;
        previous.Cancel();
        previous.Dispose();
    }

    private CancellationTokenSource BeginEditLoad()
    {
        CancelEditLoad();
        editLoadCancellation = new CancellationTokenSource();
        return editLoadCancellation;
    }

    private void EndEditLoad(CancellationTokenSource cancellation)
    {
        if (ReferenceEquals(cancellation, editLoadCancellation))
        {
            editLoadCancellation = null;
            cancellation.Dispose();
        }
    }

    private EditorAppearance CreateEditorAppearance()
    {
        var current = settings.Current;
        var size = current.FontSize * EditorFontScale * ZoomPercent / PercentPerUnit;
        return new EditorAppearance(theme.IsDark, current.CodeFontFamily, size, ToArgb(theme.Surface), ToArgb(theme.Accent));
    }

    private static uint ToArgb(System.Windows.Media.Color color) =>
        ((uint)color.A << ArgbAlphaShift) | ((uint)color.R << ArgbRedShift) | ((uint)color.G << ArgbGreenShift) | color.B;
}
