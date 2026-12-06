using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace cMdViewer.Core.Rendering;

/// <summary>A CPU-bound enumeration already running on a worker thread; it can be read once, and disposing it stops the worker.</summary>
public sealed class SectionStream<T> : IAsyncEnumerable<T>, IAsyncDisposable
{
    private const int BufferedItems = 16;
    private const string ReadTwiceMessage = "A section stream can only be read once.";

    private readonly Channel<T> channel = Channel.CreateBounded<T>(new BoundedChannelOptions(BufferedItems)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait,
    });

    private readonly CancellationTokenSource producerCancellation;
    private readonly Task producer;
    private int isRead;
    private int isDisposed;

    internal SectionStream(IEnumerable<T> source, CancellationToken cancellationToken)
    {
        producerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = producerCancellation.Token;
        producer = Task.Run(() => ProduceAsync(source, channel.Writer, token), CancellationToken.None);
    }

    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref isRead, 1) != 0)
        {
            throw new InvalidOperationException(ReadTwiceMessage);
        }

        return ReadAllAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
    }

    /// <summary>Stops the worker and waits for it, so it never outlives the load that started it; every caller waits, the first one cancels.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0)
        {
            await producer;
            return;
        }

        await producerCancellation.CancelAsync();
        await producer;
        producerCancellation.Dispose();
    }

    private async IAsyncEnumerable<T> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }
        }
        finally
        {
            // Stops the worker when the consumer abandons the stream early.
            await DisposeAsync();
        }
    }

    private static async Task ProduceAsync(IEnumerable<T> source, ChannelWriter<T> writer, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var item in source)
            {
                await writer.WriteAsync(item, cancellationToken);
            }

            writer.Complete();
        }
        catch (Exception exception)
        {
            writer.Complete(exception);
        }
    }
}
