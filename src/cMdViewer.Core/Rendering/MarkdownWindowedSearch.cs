using System.Buffers;
using System.Text;

namespace cMdViewer.Core.Rendering;

/// <summary>Counts a term in the indexed text of every chunk, in parallel and without copying more than one chunk's text per thread.</summary>
internal static class MarkdownWindowedSearch
{
    /// <summary>Collapses every run of whitespace to one space and trims the ends, the way the indexed text is normalised.</summary>
    public static string NormalizeTerm(string term)
    {
        var builder = new StringBuilder(term.Length);
        var pendingSpace = false;
        foreach (var character in term)
        {
            if (MarkdownWindowedTextWriter.IsCollapsibleWhitespace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    public static int[] CountPerChunk(MarkdownWindowedChunkText[] texts, string normalizedTerm, int parallelism, CancellationToken cancellationToken)
    {
        var counts = new int[texts.Length];
        if (normalizedTerm.Length == 0)
        {
            return counts;
        }

        var scratchChars = texts.Max(text => text.CharCount);
        var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken };
        Parallel.For(
            0,
            texts.Length,
            options,
            () => ArrayPool<char>.Shared.Rent(scratchChars),
            (index, _, scratch) =>
            {
                counts[index] = Count(texts[index].Read(scratch), normalizedTerm);
                return scratch;
            },
            scratch => ArrayPool<char>.Shared.Return(scratch));
        return counts;
    }

    /// <summary>Counts the matches of <paramref name="term"/>, ignoring case and never letting two of them overlap.</summary>
    internal static int Count(ReadOnlySpan<char> text, ReadOnlySpan<char> term)
    {
        var count = 0;
        var offset = 0;
        while (offset <= text.Length - term.Length)
        {
            var index = text[offset..].IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                break;
            }

            count++;
            offset += index + term.Length;
        }

        return count;
    }
}
