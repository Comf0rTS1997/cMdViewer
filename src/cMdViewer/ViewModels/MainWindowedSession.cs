using cMdViewer.Core.Rendering;

namespace cMdViewer.ViewModels;

/// <summary>One windowed document while it is shown: its index, the work that serves its chunks, and the waits on its index pass.</summary>
internal sealed class MainWindowedSession : IDisposable
{
    // Two renders keep the chunks near the window coming without taking every core from the page.
    private const int MaxConcurrentRenders = 2;

    private readonly CancellationTokenSource cancellation = new();
    private readonly CancellationToken token;
    private readonly SemaphoreSlim renderSlots = new(MaxConcurrentRenders);
    private readonly TaskCompletionSource passStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource published = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool isIndexStopped;
    private bool isDisposed;

    public MainWindowedSession(MarkdownWindowedDocument document)
    {
        Document = document;
        token = cancellation.Token;
    }

    public MarkdownWindowedDocument Document { get; }

    /// <summary>Ends when the session is released, which stops its pass and every pending render.</summary>
    public CancellationToken Token => token;

    /// <summary>The surface's generation of this document's load, known once the surface began it.</summary>
    public int Generation { get; set; }

    public bool IsPassStarted => passStarted.Task.IsCompleted;

    /// <summary>True while a slice-by-slice fill of the outline is under way, so only one runs at a time.</summary>
    public bool IsPumpingOutline { get; set; }

    public bool IsIndexComplete => Document.PublishedChunkCount >= Document.ChunkCount;

    /// <summary>Starts the index pass once; the observer is called on a worker thread for each chunk it publishes and must return promptly.</summary>
    public MarkdownWindowedIndexPass StartPass(Action<MarkdownWindowedProgress> observer)
    {
        var pass = Document.StartIndexPass(new PassProgress(this, observer), token);
        passStarted.TrySetResult();
        return pass;
    }

    /// <summary>Wakes everything waiting for the index once the pass ended, whether it finished, failed or was cancelled.</summary>
    public void MarkIndexStopped()
    {
        isIndexStopped = true;
        SignalPublished();
    }

    public Task WaitForPassStartAsync(CancellationToken cancellationToken) => passStarted.Task.WaitAsync(cancellationToken);

    /// <summary>Renders a chunk on a worker thread; a chunk after the first waits, without holding a render slot, until the pass has its heading ids.</summary>
    public async Task<string> RenderAsync(int index)
    {
        if (index > 0)
        {
            await WaitForPublishedAsync(index).ConfigureAwait(false);
        }

        await renderSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var chunk = await Task.Run(() => Document.RenderChunkAsync(index, token).AsTask(), token).ConfigureAwait(false);
            return chunk.Html;
        }
        finally
        {
            renderSlots.Release();
        }
    }

    /// <summary>Finds the chunk of a heading id, waiting for the pass to publish it; null when the pass ended without it.</summary>
    public async Task<int?> ResolveChunkAsync(string id)
    {
        while (true)
        {
            // Both are read before the lookup, so a publication after it still wakes the wait below.
            var changed = Volatile.Read(ref published).Task;
            var stopped = isIndexStopped;
            if (Document.TryFindChunk(id, out var chunk))
            {
                return chunk;
            }

            if (stopped)
            {
                return null;
            }

            await changed.WaitAsync(token).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        cancellation.Cancel();
        cancellation.Dispose();
    }

    private async Task WaitForPublishedAsync(int index)
    {
        await passStarted.Task.WaitAsync(token).ConfigureAwait(false);
        while (true)
        {
            var changed = Volatile.Read(ref published).Task;
            if (Document.PublishedChunkCount > index || isIndexStopped)
            {
                return;
            }

            await changed.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void SignalPublished() => Interlocked.Exchange(ref published, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    private sealed class PassProgress(MainWindowedSession session, Action<MarkdownWindowedProgress> observer) : IProgress<MarkdownWindowedProgress>
    {
        public void Report(MarkdownWindowedProgress value)
        {
            session.SignalPublished();
            observer(value);
        }
    }
}
