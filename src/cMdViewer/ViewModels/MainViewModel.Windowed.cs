using System.Diagnostics;
using System.Globalization;
using System.Net;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

/// <summary>Loading of documents too large to hold in the page: the first chunk, the chunks the page asks for, and the background index behind the outline and find.</summary>
public sealed partial class MainViewModel
{
    private const string LargeFileStatus = "large file, loaded on demand";
    private const string IndexStatusFormat = "Indexing for search… {0}%";
    private const string IndexFailedPrefix = "Indexing the document for search failed: ";
    private const string ChunkFailedPrefix = "Part of the document could not be shown: ";
    private const string AnchorFailedPrefix = "Could not jump to the link: ";
    private const string OutlineFailedPrefix = "The outline could not be completed: ";
    private const string ChunkErrorTitle = "This part of the document could not be shown";
    private const int FirstChunk = 0;
    private const int PercentPerFraction = 100;
    private const int OutlineItemsPerClockCheck = 64;

    // A slice is about what one frame can take, so the sidebar fills while input and painting keep their turn between slices.
    private static readonly TimeSpan OutlineSliceBudget = TimeSpan.FromMilliseconds(12);

    private MainWindowedSession? windowed;

    /// <summary>Where a reload opens: the heading the reader was at and the chunk the old document had it in.</summary>
    private sealed record WindowedAnchor(int Chunk, string Id);

    private bool IsCurrent(MainWindowedSession session) => ReferenceEquals(windowed, session) && !session.Token.IsCancellationRequested;

    /// <summary>The loading bar ends when the page has its first chunks; the index pass runs on after that and has its own progress.</summary>
    private async Task ShowWindowedAsync(DocumentSource source, HistoryMove move, bool keepPosition, CancellationToken token)
    {
        var anchor = keepPosition ? CaptureReloadAnchor() : null;
        var opened = await Task.Run(() => OpenWindowedDocument(source.Text, token), token);
        AppStartupTrace.MarkTab(AppStartupTrace.WindowedOpened, surface);
        var session = new MainWindowedSession(opened.Document);
        try
        {
            ApplyDocument(source, move, session);
            await BeginWindowedAsync(source.Path, keepPosition, session, opened.First, anchor, token);
        }
        catch (Exception)
        {
            // A document that never got its first view has nobody to serve, so its text is let go at once.
            ReleaseWindowed(session);
            throw;
        }
    }

    private (MarkdownWindowedDocument Document, MarkdownWindowedChunk First) OpenWindowedDocument(string text, CancellationToken token)
    {
        var document = renderer.OpenWindowed(text, token);
        return (document, document.RenderFirstChunk(token));
    }

    /// <summary>The anchor chunk comes from the document being replaced, which is the only one that knows where the reader is.</summary>
    private WindowedAnchor? CaptureReloadAnchor()
    {
        if (windowed is not { } session || SelectedHeading is not { } heading || !session.Document.TryFindChunk(heading.Id, out var chunk))
        {
            return null;
        }

        return new WindowedAnchor(chunk, heading.Id);
    }

    private async Task BeginWindowedAsync(
        string path,
        bool keepPosition,
        MainWindowedSession session,
        MarkdownWindowedChunk first,
        WindowedAnchor? anchor,
        CancellationToken token)
    {
        var layout = new WindowedDocumentLayout(session.Document.ChunkCharCounts, windowedPolicy.LiveBudgetChars, anchor?.Chunk, anchor?.Id);
        var begin = surface.BeginWindowedDocumentAsync(path, keepPosition, layout, token);
        session.Generation = surface.CurrentGeneration;
        if (anchor is { Chunk: > FirstChunk })
        {
            // The first view waits for the anchor's chunk, whose heading ids only the pass can give, so the pass cannot wait for the first view.
            StartIndexing(session);
        }
        else
        {
            surface.ShowChunk(session.Generation, FirstChunk, first.Html);
            AppStartupTrace.MarkTabOnce(AppStartupTrace.FirstChunkPosted, surface);
        }

        await begin;
        PublishProgress(CompleteProgress);
        if (IsCurrent(session) && !session.IsPassStarted)
        {
            StartIndexing(session);
        }
    }

    private void AttachWindowed(MainWindowedSession? session)
    {
        ReleaseWindowed();
        windowed = session;
        IsWindowed = session is not null;
        if (session is not null && IsFindOpen && !string.IsNullOrWhiteSpace(FindText))
        {
            // The new document answers the term the reader still has in the box.
            RunWindowedFind(session, FindText, TimeSpan.Zero);
        }
    }

    private void ReleaseWindowed()
    {
        if (windowed is { } session)
        {
            ReleaseWindowed(session);
        }
    }

    /// <summary>Detaches first, so continuations that run inline while the session stops see it is no longer current.</summary>
    private void ReleaseWindowed(MainWindowedSession session)
    {
        if (ReferenceEquals(windowed, session))
        {
            windowed = null;
            ResetWindowedState();
        }

        session.Dispose();
    }

    private void ResetWindowedState()
    {
        IsIndexing = false;
        IndexProgress = 0;
        IndexStatusText = string.Empty;
        if (ResetWindowedFind())
        {
            FindStatus = string.Empty;
        }
    }

    private void StartIndexing(MainWindowedSession session)
    {
        IsIndexing = true;
        IndexProgress = 0;
        IndexStatusText = FormatIndexStatus(0);
        var pass = session.StartPass(progress => ui.Run(() => ApplyIndexProgress(session, progress.Fraction)));

        // ConsumeIndexAsync reports its own failures, so the task can be dropped safely.
        _ = ConsumeIndexAsync(session, pass);
    }

    private void ApplyIndexProgress(MainWindowedSession session, double fraction)
    {
        if (!IsCurrent(session) || !IsIndexing)
        {
            return;
        }

        if (fraction >= CompleteProgress || fraction - IndexProgress >= ProgressStep)
        {
            IndexProgress = fraction;
        }

        IndexStatusText = FormatIndexStatus(ToPercent(fraction));
        RefreshQueuedFindStatus(ToPercent(fraction));
    }

    private static int ToPercent(double fraction) => (int)(fraction * PercentPerFraction);

    private static string FormatIndexStatus(int percent) => string.Format(CultureInfo.CurrentCulture, IndexStatusFormat, percent);

    private async Task ConsumeIndexAsync(MainWindowedSession session, MarkdownWindowedIndexPass pass)
    {
        var completed = false;
        try
        {
            await foreach (var indexed in pass.WithCancellation(session.Token))
            {
                if (!IsCurrent(session))
                {
                    return;
                }

                foreach (var heading in indexed.Headings)
                {
                    pendingOutline.Add(heading);
                }

                StartOutlinePump(session);
            }

            completed = true;
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // The document was replaced or closed, so there is no outline or find left to finish.
        }
        catch (Exception exception)
        {
            // User-operation boundary: the pass runs on its own, so its failure is shown rather than lost in a dropped task.
            if (IsCurrent(session))
            {
                ErrorMessage = IndexFailedPrefix + exception.Message;
            }
        }
        finally
        {
            session.MarkIndexStopped();
            FinishIndexing(session, completed);
        }
    }

    private void FinishIndexing(MainWindowedSession session, bool completed)
    {
        if (!IsCurrent(session))
        {
            return;
        }

        IsIndexing = false;
        IndexProgress = completed ? CompleteProgress : 0;
        IndexStatusText = string.Empty;
        if (completed)
        {
            AppStartupTrace.MarkTab(AppStartupTrace.IndexPassDone, surface);
        }
    }

    private void StartOutlinePump(MainWindowedSession session)
    {
        if (session.IsPumpingOutline)
        {
            return;
        }

        session.IsPumpingOutline = true;

        // PumpOutlineAsync reports its own failures, so the task can be dropped safely.
        _ = PumpOutlineAsync(session);
    }

    private async Task PumpOutlineAsync(MainWindowedSession session)
    {
        try
        {
            while (IsCurrent(session) && pendingOutline.Count > 0)
            {
                AddOutlineSlice();
                await ui.YieldAsync();
            }
        }
        catch (Exception exception)
        {
            // User-operation boundary: the fill runs on its own, so its failure is shown rather than lost in a dropped task.
            ErrorMessage = OutlineFailedPrefix + Truncate(exception.Message);
        }
        finally
        {
            session.IsPumpingOutline = false;
        }
    }

    /// <summary>Adds items for one slice of time, which adapts to how long the list takes per item, then returns so the UI thread can serve input and painting.</summary>
    private void AddOutlineSlice()
    {
        var started = Stopwatch.GetTimestamp();
        do
        {
            foreach (var item in pendingOutline.Take(OutlineItemsPerClockCheck))
            {
                Outline.Add(item);
                outlineById.TryAdd(item.Id, item);
            }
        }
        while (pendingOutline.Count > 0 && Stopwatch.GetElapsedTime(started) < OutlineSliceBudget);
    }

    private void OnChunksRequested(object? sender, ChunkRequest request)
    {
        if (windowed is not { } session || request.Generation != session.Generation)
        {
            return;
        }

        // ServeChunksAsync reports its own failures, so the task can be dropped safely.
        _ = ServeChunksAsync(session, request);
    }

    private async Task ServeChunksAsync(MainWindowedSession session, ChunkRequest request)
    {
        // Every render starts now, so a few run at once, while the answers still go out in the order the page asked for the chunks.
        var renders = request.Indexes.Select(index => RenderChunkOrErrorAsync(session, index)).ToArray();
        try
        {
            for (var position = 0; position < renders.Length; position++)
            {
                var html = await renders[position];
                if (!IsCurrent(session))
                {
                    return;
                }

                surface.ShowChunk(request.Generation, request.Indexes[position], html);
            }
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // The document was replaced or closed, so nobody waits for these chunks any more.
        }
        catch (Exception exception)
        {
            // User-operation boundary: the page asked on its own, so a failure to answer is shown rather than lost.
            ErrorMessage = ChunkFailedPrefix + Truncate(exception.Message);
        }
    }

    /// <summary>The page never gives up on a chunk it asked for, so a render that fails is answered with a notice in its place.</summary>
    private async Task<string> RenderChunkOrErrorAsync(MainWindowedSession session, int index)
    {
        try
        {
            return await session.RenderAsync(index);
        }
        catch (Exception exception) when (!session.Token.IsCancellationRequested)
        {
            ErrorMessage = ChunkFailedPrefix + Truncate(exception.Message);
            return ChunkErrorHtml(exception.Message);
        }
    }

    private static string ChunkErrorHtml(string message) =>
        $"<div class=\"diagram-error\"><strong>{ChunkErrorTitle}</strong><pre>{WebUtility.HtmlEncode(Truncate(message))}</pre></div>";

    private void OnAnchorMissing(object? sender, AnchorRequest request)
    {
        if (windowed is not { } session || request.Generation != session.Generation)
        {
            return;
        }

        // ScrollToAnchorAsync reports its own failures, so the task can be dropped safely.
        _ = ScrollToAnchorAsync(session, request.Id);
    }

    private async Task ScrollToAnchorAsync(MainWindowedSession session, string id)
    {
        try
        {
            if (await session.ResolveChunkAsync(id) is { } chunk && IsCurrent(session))
            {
                surface.ScrollToChunkHeading(session.Generation, chunk, id);
            }
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // The document was replaced or closed before the heading was found.
        }
        catch (Exception exception)
        {
            // User-operation boundary: the link was followed on its own, so a failure to resolve it is shown rather than lost.
            ErrorMessage = AnchorFailedPrefix + Truncate(exception.Message);
        }
    }
}
