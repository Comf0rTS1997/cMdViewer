using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace cMdViewer.Core.Rendering;

/// <summary>Indexes every chunk on background threads and hands the results over in document order; read it once, and dispose it to stop it.</summary>
public sealed class MarkdownWindowedIndexPass : IAsyncEnumerable<MarkdownWindowedIndexedChunk>, IAsyncDisposable
{
    private const string ReadTwiceMessage = "An index pass can only be read once.";

    private readonly MarkdownWindowedDocument document;
    private readonly MarkdownWindowedIndexStore index;
    private readonly IProgress<MarkdownWindowedProgress> progress;
    private readonly int chunkCount;

    // Writes happen under the sequence lock, so there is never more than one at a time.
    private readonly Channel<MarkdownWindowedIndexedChunk> channel = Channel.CreateUnbounded<MarkdownWindowedIndexedChunk>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = true,
    });

    private readonly CancellationTokenSource cancellation;
    private readonly object sequenceLock = new();

    // Chunks scanned ahead of the chunks before them wait here until their turn.
    private readonly MarkdownWindowedChunkScan?[] pending;
    private readonly HeadingSlugger slugger = new();
    private readonly Task[] workers;
    private readonly Task completion;
    private Exception? failure;
    private int nextChunk;
    private int nextPublished;
    private int isRead;
    private int isDisposed;

    internal MarkdownWindowedIndexPass(
        MarkdownWindowedDocument document,
        MarkdownWindowedIndexStore index,
        IProgress<MarkdownWindowedProgress> progress,
        int parallelism,
        CancellationToken cancellationToken)
    {
        index.MarkRunning();
        this.document = document;
        this.index = index;
        this.progress = progress;
        chunkCount = document.ChunkCount;
        pending = new MarkdownWindowedChunkScan?[chunkCount];
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Long-running loops get threads of their own, so they never starve the pool that serves chunk requests.
        var token = cancellation.Token;
        workers = Enumerable.Range(0, Math.Min(parallelism, chunkCount))
            .Select(_ => Task.Factory.StartNew(() => Work(token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))
            .ToArray();
        completion = FinishAsync();
    }

    public IAsyncEnumerator<MarkdownWindowedIndexedChunk> GetAsyncEnumerator(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref isRead, 1) != 0)
        {
            throw new InvalidOperationException(ReadTwiceMessage);
        }

        return ReadAllAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
    }

    /// <summary>Stops the workers and waits for them; what was already published stays available from the document.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0)
        {
            await completion.ConfigureAwait(false);
            return;
        }

        await cancellation.CancelAsync().ConfigureAwait(false);
        await completion.ConfigureAwait(false);
        cancellation.Dispose();
    }

    private async IAsyncEnumerable<MarkdownWindowedIndexedChunk> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
        finally
        {
            // Stops the workers when the consumer abandons the pass early.
            await DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Work(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var chunk = Interlocked.Increment(ref nextChunk) - 1;
                if (chunk >= chunkCount)
                {
                    return;
                }

                Submit(chunk, document.Scan(chunk, token));
            }
        }
        catch (Exception exception)
        {
            // Surfaced once every worker has stopped, and the others stop as soon as they notice.
            Interlocked.CompareExchange(ref failure, exception, null);
            cancellation.Cancel();
        }
    }

    private void Submit(int chunk, MarkdownWindowedChunkScan scan)
    {
        lock (sequenceLock)
        {
            pending[chunk] = scan;
            while (nextPublished < chunkCount && pending[nextPublished] is { } ready)
            {
                pending[nextPublished] = null;
                Publish(nextPublished, ready);
                nextPublished++;
            }
        }
    }

    // Ids are assigned here, in chunk order, because a heading's id depends on every heading before it.
    private void Publish(int chunk, MarkdownWindowedChunkScan scan)
    {
        var headings = new MarkdownHeading[scan.Headings.Count];
        var ids = new string[headings.Length];
        for (var position = 0; position < headings.Length; position++)
        {
            ids[position] = slugger.Create(scan.Headings[position].Text);
            headings[position] = scan.Headings[position] with { Id = ids[position] };
        }

        index.Publish(chunk, ids, scan.Text);
        channel.Writer.TryWrite(new MarkdownWindowedIndexedChunk(chunk, headings));
        progress.Report(new MarkdownWindowedProgress(chunk + 1, chunkCount));
    }

    private async Task FinishAsync()
    {
        await Task.WhenAll(workers).ConfigureAwait(false);
        if (failure is { } exception)
        {
            Stop(exception);
        }
        else if (index.PublishedCount < chunkCount)
        {
            Stop(new OperationCanceledException(cancellation.Token));
        }
        else
        {
            channel.Writer.Complete();
            index.MarkCompleted();
        }
    }

    private void Stop(Exception reason)
    {
        channel.Writer.Complete(reason);
        index.MarkStopped(reason);
    }
}
