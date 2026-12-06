using cMdViewer.Core.Rendering;

namespace cMdViewer.Tests;

public sealed class SectionStreamerTests
{
    // More items than the stream buffers, so the worker has to wait for the reader at least once.
    private const int ManyItems = 100;

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Start_ProducesBeforeAnythingReads_AndLosesNothing()
    {
        var firstProduced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEnumerable<int> Signalling()
        {
            for (var item = 0; item < ManyItems; item++)
            {
                firstProduced.TrySetResult();
                yield return item;
            }
        }

        await using var stream = SectionStreamer.Start(Signalling(), CancellationToken.None);
        await firstProduced.Task.WaitAsync(WaitTimeout);
        var items = new List<int>();
        await foreach (var item in stream)
        {
            items.Add(item);
        }

        Assert.Equal(Enumerable.Range(0, ManyItems), items);
    }

    [Fact]
    public async Task Start_DisposedWithoutBeingRead_StopsTheWorkerBeforeReturning()
    {
        var source = new EndlessSource();

        var stream = SectionStreamer.Start(source.Items(), CancellationToken.None);
        await stream.DisposeAsync();

        Assert.True(source.Stopped.Task.IsCompleted);
    }

    [Fact]
    public async Task Start_CancelledThroughItsToken_StopsTheWorker_AndTheReaderSeesTheCancellation()
    {
        using var cts = new CancellationTokenSource();
        var source = new EndlessSource();
        await using var stream = SectionStreamer.Start(source.Items(), cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in stream)
            {
            }
        });
        Assert.True(source.Stopped.Task.IsCompleted);
    }

    [Fact]
    public async Task Start_CanOnlyBeReadOnce()
    {
        await using var stream = SectionStreamer.Start(Enumerable.Range(0, 3), CancellationToken.None);
        await using var first = stream.GetAsyncEnumerator(CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() => stream.GetAsyncEnumerator(CancellationToken.None));
    }

    [Fact]
    public async Task Stream_DeliversItemsInOrder()
    {
        var items = new List<int>();
        await foreach (var item in SectionStreamer.Stream(Enumerable.Range(0, 100), CancellationToken.None))
        {
            items.Add(item);
        }

        Assert.Equal(Enumerable.Range(0, 100), items);
    }

    [Fact]
    public async Task Stream_PropagatesProducerExceptions()
    {
        static IEnumerable<int> Failing()
        {
            yield return 1;
            throw new InvalidOperationException("boom");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in SectionStreamer.Stream(Failing(), CancellationToken.None))
            {
            }
        });
    }

    [Fact]
    public async Task Stream_StopsTheProducerWhenTheConsumerQuitsEarly()
    {
        var produced = 0;
        IEnumerable<int> Endless()
        {
            while (true)
            {
                Interlocked.Increment(ref produced);
                yield return 0;
            }
        }

        await foreach (var _ in SectionStreamer.Stream(Endless(), CancellationToken.None))
        {
            break;
        }

        var snapshot = produced;
        await Task.Delay(100);

        Assert.Equal(snapshot, produced);
    }

    [Fact]
    public async Task Stream_ObservesCancellation()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in SectionStreamer.Stream(Enumerable.Range(0, 1000), cts.Token))
            {
                if (item == 3)
                {
                    await cts.CancelAsync();
                }
            }
        });
    }

    /// <summary>Yields forever and records when its enumeration is let go.</summary>
    private sealed class EndlessSource
    {
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IEnumerable<int> Items()
        {
            try
            {
                while (true)
                {
                    yield return 0;
                }
            }
            finally
            {
                Stopped.TrySetResult();
            }
        }
    }
}
