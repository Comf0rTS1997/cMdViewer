using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace cMdViewer.Core.Rendering;

/// <summary>What the index pass has published for a windowed document, readable from any thread while a single writer adds chunks in order.</summary>
internal sealed class MarkdownWindowedIndexStore(int chunkCount)
{
    private const string NotStartedMessage = "The index pass has not been started, so {0} is not available yet.";
    private const string StoppedMessage = "The index pass stopped before {0} was available.";
    private const string StartedTwiceMessage = "An index pass can only be started once per document.";

    private readonly string[]?[] chunkIds = new string[chunkCount][];
    private readonly MarkdownWindowedChunkText[] chunkTexts = new MarkdownWindowedChunkText[chunkCount];
    private readonly ConcurrentDictionary<string, int> chunkById = new(StringComparer.Ordinal);
    private TaskCompletionSource progress = NewSignal();
    private Exception? stopReason;
    private int publishedCount;
    private int state;

    private enum PassState
    {
        NotStarted,
        Running,
        Completed,
        Stopped,
    }

    public int PublishedCount => Volatile.Read(ref publishedCount);

    /// <summary>The text of every chunk; it is only complete once the pass has completed.</summary>
    public MarkdownWindowedChunkText[] Texts => chunkTexts;

    public void MarkRunning()
    {
        if (Interlocked.CompareExchange(ref state, (int)PassState.Running, (int)PassState.NotStarted) != (int)PassState.NotStarted)
        {
            throw new InvalidOperationException(StartedTwiceMessage);
        }
    }

    public void MarkCompleted() => Finish(PassState.Completed);

    /// <summary>Whatever was published stays readable; only what the pass never reached can no longer be waited for.</summary>
    public void MarkStopped(Exception reason)
    {
        stopReason = reason;
        Finish(PassState.Stopped);
    }

    /// <summary>Publishes the next chunk; callers must call it one at a time, in chunk order.</summary>
    public void Publish(int chunk, string[] ids, MarkdownWindowedChunkText text)
    {
        if (chunk != PublishedCount)
        {
            throw new InvalidOperationException($"Chunk {chunk} was published out of order; {PublishedCount} chunks were published before it.");
        }

        foreach (var id in ids)
        {
            chunkById.TryAdd(id, chunk);
        }

        chunkTexts[chunk] = text;

        // Everything goes in before the count moves, so a reader that sees the count also sees it all.
        Volatile.Write(ref chunkIds[chunk], ids);
        Volatile.Write(ref publishedCount, chunk + 1);
        Signal();
    }

    public bool TryFindChunk(string headingId, out int chunk) => chunkById.TryGetValue(headingId, out chunk);

    public bool TryGetIds(int chunk, [NotNullWhen(true)] out string[]? ids)
    {
        ids = Volatile.Read(ref chunkIds[chunk]);
        return ids is not null;
    }

    /// <summary>Waits for the running pass to publish the chunk, and fails at once when no pass is running that could.</summary>
    public async ValueTask<string[]> WaitForIdsAsync(int chunk, CancellationToken cancellationToken)
    {
        while (true)
        {
            // The signal is taken before the checks, so a publish after them completes it and no wake-up is lost.
            var signal = Volatile.Read(ref progress);
            var current = (PassState)Volatile.Read(ref state);
            if (TryGetIds(chunk, out var ids))
            {
                return ids;
            }

            ThrowWhenNoPassCanPublish(current, $"chunk {chunk}");
            await signal.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for the running pass to publish every chunk, and fails at once when no pass is running that could.</summary>
    public async ValueTask WaitForCompletionAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var signal = Volatile.Read(ref progress);
            var current = (PassState)Volatile.Read(ref state);
            if (current == PassState.Completed)
            {
                return;
            }

            ThrowWhenNoPassCanPublish(current, "the whole index");
            await signal.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void ThrowWhenNoPassCanPublish(PassState current, string target)
    {
        switch (current)
        {
            case PassState.NotStarted:
                throw new InvalidOperationException(string.Format(NotStartedMessage, target));
            case PassState.Stopped when stopReason is OperationCanceledException cancelled:
                throw new OperationCanceledException(string.Format(StoppedMessage, target), cancelled);
            case PassState.Stopped:
                throw new InvalidOperationException(string.Format(StoppedMessage, target), stopReason);
        }
    }

    private void Finish(PassState final)
    {
        Volatile.Write(ref state, (int)final);
        Signal();
    }

    private void Signal() => Interlocked.Exchange(ref progress, NewSignal()).TrySetResult();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
