using System.Globalization;
using cMdViewer.Core.Rendering;

namespace cMdViewer.ViewModels;

/// <summary>The matches of one find term over a whole windowed document and which of them is active, with the page's exact counts folded in as it reports them.</summary>
public sealed class MainWindowedFind
{
    private const string NoResultsText = "No results";
    private const string IndexingFormat = "Indexing… {0}%";
    private const string ActiveFormat = "{0:N0} of {1:N0}";
    private const string ResultsFormat = "{0:N0} results";
    private const int NoMatch = -1;

    private MarkdownWindowedSearchResult result;
    private (int Chunk, int Ordinal)? active;

    private MainWindowedFind(MarkdownWindowedSearchResult result)
    {
        this.result = result;
    }

    /// <summary>The term as the page was told to highlight it.</summary>
    public string Term => result.Term;

    public int Total => result.Total;

    /// <summary>The chunk and the place inside it of the active match; null when there is none.</summary>
    public (int Chunk, int Ordinal)? Active => active;

    /// <summary>Starts with the first match in the chunk, or after it, that the reader is in, and wraps to the first match of the document when none follows.</summary>
    public static MainWindowedFind Start(MarkdownWindowedSearchResult result, int startChunk)
    {
        var find = new MainWindowedFind(result);
        if (result.Total > 0)
        {
            var first = find.MatchesBefore(startChunk);
            find.Activate(first < result.Total ? first : 0);
        }

        return find;
    }

    public static string FormatIndexing(int percent) => string.Format(CultureInfo.CurrentCulture, IndexingFormat, percent);

    /// <summary>Moves the active match forward or back, wrapping around the document; with none active, forward starts at the first match and back at the last.</summary>
    public void Step(int direction)
    {
        if (result.Total == 0)
        {
            return;
        }

        var current = ActiveNumber() ?? (direction > 0 ? NoMatch : result.Total);
        var next = (((current + direction) % result.Total) + result.Total) % result.Total;
        Activate(next);
    }

    /// <summary>Replaces a chunk's count with the page's exact one; true when anything changed, so the status must be redrawn.</summary>
    public bool Reconcile(int chunk, int count)
    {
        if (chunk < 0 || chunk >= result.ChunkCounts.Count || result.ChunkCounts[chunk] == count)
        {
            return false;
        }

        result = result.WithChunkCount(chunk, count);
        KeepActiveMatch(chunk, count);
        return true;
    }

    public string FormatStatus()
    {
        if (result.Total == 0)
        {
            return NoResultsText;
        }

        return ActiveNumber() is { } number
            ? string.Format(CultureInfo.CurrentCulture, ActiveFormat, number + 1, result.Total)
            : string.Format(CultureInfo.CurrentCulture, ResultsFormat, result.Total);
    }

    // Zero-based place among all matches of the document.
    private int? ActiveNumber() => active is { } place ? MatchesBefore(place.Chunk) + place.Ordinal : null;

    private int MatchesBefore(int chunk)
    {
        var total = 0;
        for (var index = 0; index < chunk && index < result.ChunkCounts.Count; index++)
        {
            total += result.ChunkCounts[index];
        }

        return total;
    }

    private void Activate(int globalIndex) => active = result.Locate(globalIndex);

    // The active match stays where it is unless its own chunk lost it, then it moves to the nearest match that is left.
    private void KeepActiveMatch(int chunk, int count)
    {
        if (active is not { } place || place.Chunk != chunk || place.Ordinal < count)
        {
            return;
        }

        if (result.Total == 0)
        {
            active = null;
        }
        else if (count > 0)
        {
            active = (chunk, count - 1);
        }
        else
        {
            Activate(Math.Min(MatchesBefore(chunk), result.Total - 1));
        }
    }
}
