namespace cMdViewer.Core.Rendering;

/// <summary>Runs a CPU-bound enumeration on a worker thread and hands items over with back-pressure.</summary>
public static class SectionStreamer
{
    /// <summary>Starts the worker at once, so its first items are ready while the caller still waits for something else; dispose the stream to stop it.</summary>
    public static SectionStream<T> Start<T>(IEnumerable<T> source, CancellationToken cancellationToken) => new(source, cancellationToken);

    /// <summary>Starts the worker only when the result is first read.</summary>
    public static async IAsyncEnumerable<T> Stream<T>(
        IEnumerable<T> source,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = Start(source, cancellationToken);
        await foreach (var item in stream.WithCancellation(cancellationToken))
        {
            yield return item;
        }
    }
}
