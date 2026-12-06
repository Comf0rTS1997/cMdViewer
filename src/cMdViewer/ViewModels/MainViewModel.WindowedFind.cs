using cMdViewer.Core.Rendering;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

/// <summary>Find over the whole of a windowed document, from its background index, since the page only holds a part of it.</summary>
public sealed partial class MainViewModel
{
    private CancellationTokenSource? windowedFindCancellation;
    private MainWindowedFind? windowedFind;

    /// <summary>Waits for typing to pause, and for the index if it is still running, then counts the term over the document and shows the first match.</summary>
    private void RunWindowedFind(MainWindowedSession session, string term, TimeSpan debounce)
    {
        ResetWindowedFind();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        windowedFindCancellation = cancellation;

        // FindInWindowedAsync reports its own failures, so the task can be dropped safely.
        _ = FindInWindowedAsync(session, term, debounce, cancellation);
    }

    private async Task FindInWindowedAsync(MainWindowedSession session, string term, TimeSpan debounce, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            if (string.IsNullOrWhiteSpace(term))
            {
                ClearWindowedHighlight(session);
                FindStatus = string.Empty;
                return;
            }

            await Task.Delay(debounce, token);
            var result = await SearchWindowedAsync(session, term, token);
            token.ThrowIfCancellationRequested();
            windowedFind = MainWindowedFind.Start(result, ViewportChunk(session));
            ShowWindowedFind(session, windowedFind);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer term, closing find or a new document replaced this search.
        }
        catch (Exception exception)
        {
            // User-operation boundary: the search runs on its own, so its failure is shown rather than lost in a dropped task.
            FindStatus = string.Empty;
            ErrorMessage = FindFailedPrefix + exception.Message;
        }
        finally
        {
            if (ReferenceEquals(windowedFindCancellation, cancellation))
            {
                windowedFindCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private async Task<MarkdownWindowedSearchResult> SearchWindowedAsync(MainWindowedSession session, string term, CancellationToken token)
    {
        if (!session.IsIndexComplete)
        {
            FindStatus = MainWindowedFind.FormatIndexing(ToPercent(IndexProgress));
        }

        await session.WaitForPassStartAsync(token);
        return await session.Document.SearchAsync(term, token);
    }

    /// <summary>The chunk of the heading the reader is at, which is as close to the viewport as the view model can tell cheaply.</summary>
    private int ViewportChunk(MainWindowedSession session) =>
        SelectedHeading is { } heading && session.Document.TryFindChunk(heading.Id, out var chunk) ? chunk : FirstChunk;

    private void ShowWindowedFind(MainWindowedSession session, MainWindowedFind find)
    {
        surface.HighlightFind(session.Generation, find.Term, find.Active?.Chunk, find.Active?.Ordinal);
        FindStatus = find.FormatStatus();
    }

    private void StepWindowedFind(MainWindowedSession session, int direction)
    {
        if (windowedFind is not { Total: > 0 } find)
        {
            return;
        }

        find.Step(direction);
        ShowWindowedFind(session, find);
    }

    private void StopWindowedFind(MainWindowedSession session)
    {
        ResetWindowedFind();
        ClearWindowedHighlight(session);
    }

    private void ClearWindowedHighlight(MainWindowedSession session)
    {
        // The page has no document of this load before the surface began it.
        if (session.Generation > 0)
        {
            surface.ClearFindHighlight(session.Generation);
        }
    }

    /// <summary>Cancels the search in progress and forgets the results; true when there was anything to forget.</summary>
    private bool ResetWindowedFind()
    {
        var wasActive = windowedFindCancellation is not null || windowedFind is not null;
        windowedFindCancellation?.Cancel();
        windowedFindCancellation = null;
        windowedFind = null;
        return wasActive;
    }

    private void RefreshQueuedFindStatus(int percent)
    {
        // Only a search still waiting for the index shows its progress; one that has results shows those.
        if (windowedFindCancellation is not null && windowedFind is null && IsFindOpen && !string.IsNullOrWhiteSpace(FindText))
        {
            FindStatus = MainWindowedFind.FormatIndexing(percent);
        }
    }

    private void OnChunkFindCountReported(object? sender, ChunkFindCount count)
    {
        if (windowed is not { } session
            || count.Generation != session.Generation
            || windowedFind is not { } find
            || !string.Equals(count.Term, find.Term, StringComparison.Ordinal))
        {
            return;
        }

        if (find.Reconcile(count.Chunk, count.Count))
        {
            FindStatus = find.FormatStatus();
        }
    }
}
