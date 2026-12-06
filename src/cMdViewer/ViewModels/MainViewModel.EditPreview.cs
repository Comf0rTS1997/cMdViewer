using System.Globalization;
using System.IO;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

/// <summary>The live preview of an edited document: rendering what was typed, keeping the outline and scroll position in step, and what an outside change to the file does.</summary>
public sealed partial class MainViewModel
{
    private const string PreviewFailedPrefix = "The preview could not be updated: ";
    private const string ChangedOnDiskFormat = "\"{0}\" changed on disk. Saving replaces it; reloading discards your changes.";

    private CancellationTokenSource? previewCancellation;
    private Task previewTask = Task.CompletedTask;
    private long previewRevision;
    private int editReloadGeneration;
    private bool isScrollSyncPending;

    private void OnEditorTextChanged(object? sender, EventArgs e) =>
        SchedulePreview(editing.Policy.PreviewDelayFor(editor?.Length ?? 0));

    private void SchedulePreview(TimeSpan delay)
    {
        CancelPreview();
        var cancellation = new CancellationTokenSource();
        previewCancellation = cancellation;
        previewTask = RefreshPreviewAsync(delay, cancellation);
    }

    private void CancelPreview()
    {
        var previous = previewCancellation;
        if (previous is null)
        {
            return;
        }

        previewCancellation = null;
        previous.Cancel();
        previous.Dispose();
    }

    /// <summary>Shows any edit still waiting out its delay at once, so closing the editor never leaves the reading view behind the text.</summary>
    private async Task FlushPreviewAsync()
    {
        if (editor is not { } current || current.Revision == previewRevision)
        {
            return;
        }

        SchedulePreview(TimeSpan.Zero);
        await previewTask;
    }

    private async Task RefreshPreviewAsync(TimeSpan delay, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(delay, token);
            if (editor is not { } current || DocumentPath is not { } path)
            {
                return;
            }

            // The snapshot is taken here, on the UI thread, where it costs nothing; turning it into a string is the worker's job.
            var revision = current.Revision;
            var snapshot = current.CreateSnapshot();
            var text = await Task.Run(snapshot.GetText, token);
            await ShowPreviewAsync(path, text, token);
            previewRevision = revision;
            RefreshEditStatus();
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // A newer edit, or the end of editing, superseded this refresh.
            return;
        }
        catch (Exception exception)
        {
            // Background boundary: a failed refresh is shown, since nobody awaits this task.
            ReportPreviewFailure(exception);
        }
    }

    private async Task ShowPreviewAsync(string path, string text, CancellationToken token)
    {
        var headings = new List<MarkdownHeading>();
        await using var sections = StartRendering(text, token);
        await surface.RefreshDocumentAsync(path, sections, section => headings.AddRange(section.Headings), token);
        token.ThrowIfCancellationRequested();
        ReplaceOutline(headings);
    }

    private void ReportPreviewFailure(Exception exception)
    {
        if (exception is SurfaceClosedException closed)
        {
            ReportViewClosed(closed);
            return;
        }

        ErrorMessage = PreviewFailedPrefix + Truncate(exception.Message);
    }

    /// <summary>The list is only rebuilt when a heading came or went, so typing inside a section never makes it flicker.</summary>
    private void ReplaceOutline(IReadOnlyList<MarkdownHeading> headings)
    {
        if (OutlineKeepsHeadings(headings))
        {
            for (var index = 0; index < headings.Count; index++)
            {
                Outline[index].Line = headings[index].Line;
            }

            return;
        }

        var selectedId = SelectedHeading?.Id;
        ClearOutline();
        foreach (var heading in headings)
        {
            pendingOutline.Add(heading);
        }

        FlushOutline();
        SelectWithoutScrolling(selectedId);
    }

    private bool OutlineKeepsHeadings(IReadOnlyList<MarkdownHeading> headings)
    {
        if (Outline.Count != headings.Count)
        {
            return false;
        }

        for (var index = 0; index < headings.Count; index++)
        {
            if (Outline[index].Id != headings[index].Id
                || Outline[index].Level != headings[index].Level
                || Outline[index].Text != OutlineItem.TextFor(headings[index]))
            {
                return false;
            }
        }

        return true;
    }

    private void SelectWithoutScrolling(string? id)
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

    private void OnEditorFirstVisibleLineChanged(object? sender, EventArgs e)
    {
        if (isScrollSyncPending)
        {
            return;
        }

        isScrollSyncPending = true;
        _ = SyncPreviewToEditorAsync();
    }

    /// <summary>Waits a moment so a drag of the scroll bar moves the preview once per pause, not once per pixel.</summary>
    private async Task SyncPreviewToEditorAsync()
    {
        await Task.Delay(editing.Policy.ScrollSyncDelay);
        isScrollSyncPending = false;
        if (editor is { } current)
        {
            ScrollPreviewTo(current.FirstVisibleLine, current.LineCount);
        }
    }

    /// <summary>The preview goes to the same stretch between two headings as the editor, by how far down that stretch the editor's top line is.</summary>
    private void ScrollPreviewTo(int line, int lineCount)
    {
        var index = LastHeadingAtOrAbove(line);
        var from = index >= 0 ? Outline[index] : null;
        var to = index + 1 < Outline.Count ? Outline[index + 1] : null;
        var start = from?.Line ?? 0;
        var end = to?.Line ?? lineCount;
        var fraction = end > start ? (double)(line - start) / (end - start) : 0;
        surface.ScrollBetweenHeadings(from?.Id, to?.Id, fraction);
    }

    // The outline is in document order, so its lines ascend and a binary search finds the heading the line is under.
    private int LastHeadingAtOrAbove(int line)
    {
        var low = 0;
        var high = Outline.Count - 1;
        var found = -1;
        while (low <= high)
        {
            var middle = (low + high) >> 1;
            if (Outline[middle].Line <= line)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    /// <summary>The file changed on disk while it is open in the editor: its own save, or another program's edit.</summary>
    private async Task ReloadEditedDocumentAsync(IMarkdownEditor current, string path, bool force)
    {
        var generation = ++editReloadGeneration;
        try
        {
            var source = await reader.ReadAsync(path, CancellationToken.None);

            // A change that came in meanwhile was read as well, and its text is the later one.
            if (!ReferenceEquals(editor, current) || generation != editReloadGeneration)
            {
                return;
            }

            // What a save writes in is the file's encoding as it is now, whether or not the text changed with it.
            documentEncoding = source.Encoding;
            savedSizeInBytes = source.SizeInBytes;
            readingStatus = FormatStatus(source, false);

            // The change this tab made itself, by saving, arrives here too, and typing after the save has not made it the file's.
            if (!force && (IsSameText(lastSaved, source.Text) || IsSameText(current.CreateSnapshot(), source.Text)))
            {
                RefreshEditStatus();
                return;
            }

            if (IsDirty && !force)
            {
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, ChangedOnDiskFormat, Path.GetFileName(path));
                return;
            }

            ApplyOutsideChange(current, path, source);
        }
        catch (Exception exception)
        {
            // Background boundary: the watcher's event has nobody to throw to, so the failure is shown.
            ReportOpenFailure(path, exception);
        }
    }

    private void ApplyOutsideChange(IMarkdownEditor current, string path, DocumentSource source)
    {
        // The editor is limited in size and windowed documents are not edited at all, whatever another program made of the file.
        if (source.Text.Length > EditorLimits.MaxEditableChars || source.Text.Length > windowedPolicy.ThresholdChars || !source.CanSaveBack)
        {
            StopEditing();

            // OpenAsync reports its own failures, so the task can be dropped safely; its start clears the message set after it.
            _ = OpenAsync(path, null, HistoryMove.None, true);
            ErrorMessage = source.CanSaveBack
                ? string.Format(CultureInfo.CurrentCulture, TooLargeToEditFormat, Path.GetFileName(path), EditorLimits.MaxEditableChars)
                : string.Format(CultureInfo.CurrentCulture, CannotSaveBackFormat, Path.GetFileName(path), source.EncodingName);
            return;
        }

        lastSaved = null;
        current.ReplaceText(source.Text);
        RefreshEditStatus();
    }

    private static bool IsSameText(IDocumentText? text, string other) =>
        text is not null && text.Length == other.Length && string.Equals(text.GetText(), other, StringComparison.Ordinal);

    /// <summary>F5 in the editor: reloads the file, after asking when that would drop edits.</summary>
    private async Task ReloadEditorByRequestAsync(IMarkdownEditor current, string path)
    {
        if (IsDirty)
        {
            var name = Path.GetFileName(path);
            if (!await ShowModalAsync(() => editing.Prompt.ConfirmDiscard(name)))
            {
                return;
            }
        }

        await ReloadEditedDocumentAsync(current, path, true);
    }
}
