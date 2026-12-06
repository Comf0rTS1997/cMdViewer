namespace cMdViewer.Core.Rendering;

/// <summary>The matches of one search term over a whole windowed document: how many there are in each chunk, and where the n-th one lies.</summary>
public sealed class MarkdownWindowedSearchResult
{
    private readonly int[] chunkCounts;

    // End of each chunk's matches in the global numbering, so a global index finds its chunk by binary search.
    private readonly int[] cumulative;

    internal MarkdownWindowedSearchResult(string term, int[] chunkCounts)
    {
        Term = term;
        this.chunkCounts = chunkCounts;
        cumulative = new int[chunkCounts.Length];
        var total = 0;
        for (var index = 0; index < chunkCounts.Length; index++)
        {
            total += chunkCounts[index];
            cumulative[index] = total;
        }

        Total = total;
    }

    /// <summary>The term as it was matched: whitespace runs collapsed to one space and the ends trimmed.</summary>
    public string Term { get; }

    public int Total { get; }

    public IReadOnlyList<int> ChunkCounts => chunkCounts;

    /// <summary>Maps the zero-based n-th match of the whole document to its chunk and to its zero-based place among that chunk's matches.</summary>
    public (int Chunk, int Ordinal) Locate(int globalIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(globalIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(globalIndex, Total);

        // The first chunk whose matches end beyond the index holds it; chunks without matches never qualify.
        var low = 0;
        var high = cumulative.Length - 1;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (cumulative[middle] > globalIndex)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        var chunkStart = low == 0 ? 0 : cumulative[low - 1];
        return (low, globalIndex - chunkStart);
    }

    /// <summary>Returns a copy with one chunk's count replaced by an exact one, for when the page counted the real text of a loaded chunk.</summary>
    public MarkdownWindowedSearchResult WithChunkCount(int chunk, int exactCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunk);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(chunk, chunkCounts.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(exactCount);
        var counts = (int[])chunkCounts.Clone();
        counts[chunk] = exactCount;
        return new MarkdownWindowedSearchResult(Term, counts);
    }
}
