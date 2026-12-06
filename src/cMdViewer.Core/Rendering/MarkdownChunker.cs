using System.Text;

namespace cMdViewer.Core.Rendering;

/// <summary>Splits large sources at safe block boundaries so each piece can be parsed, rendered, and discarded on its own.</summary>
internal static class MarkdownChunker
{
    internal const int TargetChunkChars = 256 * 1024;
    internal const int HardChunkChars = 2 * 1024 * 1024;
    private const string FootnotePrefix = MarkdownLineSyntax.FootnotePrefix;
    private const char LabelEnd = ']';

    public static IEnumerable<MarkdownChunk> Split(string text) => Split(text, TargetChunkChars, HardChunkChars);

    /// <summary>Splits before an ATX heading once a chunk reaches <paramref name="targetChunkChars"/>, or before any line after a blank one at <paramref name="hardChunkChars"/>.</summary>
    internal static IEnumerable<MarkdownChunk> Split(string text, int targetChunkChars, int hardChunkChars)
    {
        if (text.Length <= targetChunkChars)
        {
            yield return new MarkdownChunk(text, 0, text.Length);
            yield break;
        }

        var definitions = MarkdownDefinitionCollector.Collect(text);
        foreach (var range in SplitRanges(text, targetChunkChars, hardChunkChars))
        {
            yield return CreateChunk(text, range.Start, range.End, definitions);
        }
    }

    /// <summary>The same split points as <see cref="Split(string, int, int)"/>, as offsets only, so a caller can index a large source without copying any of it.</summary>
    internal static IEnumerable<MarkdownChunkRange> SplitRanges(string text, int targetChunkChars, int hardChunkChars)
    {
        if (text.Length <= targetChunkChars)
        {
            yield return new MarkdownChunkRange(0, text.Length);
            yield break;
        }

        var chunkStart = 0;
        var previousBlank = false;
        var scanner = new MarkdownSourceScanner(text);
        while (scanner.MoveNext())
        {
            var line = scanner.Line;
            var isBlank = line.IsWhiteSpace();
            var size = scanner.LineStart - chunkStart;
            var insideBlock = scanner.InFencedBlock || scanner.InContainer;
            if (!insideBlock && CanSplitBefore(line, previousBlank, size, targetChunkChars, hardChunkChars))
            {
                yield return new MarkdownChunkRange(chunkStart, scanner.LineStart);
                chunkStart = scanner.LineStart;
            }

            previousBlank = isBlank;
        }

        yield return new MarkdownChunkRange(chunkStart, text.Length);
    }

    private static bool CanSplitBefore(ReadOnlySpan<char> line, bool previousBlank, int size, int targetChunkChars, int hardChunkChars)
    {
        if (line.IsEmpty || line[0] is ' ' or '\t')
        {
            return false;
        }

        if (size >= targetChunkChars && MarkdownLineSyntax.IsAtxHeading(line))
        {
            return true;
        }

        // A chunk that started with --- could read as YAML front matter.
        return size >= hardChunkChars && previousBlank && !MarkdownLineSyntax.IsFrontMatterFence(line);
    }

    internal static MarkdownChunk CreateChunk(string text, int start, int end, List<MarkdownDefinition> definitions)
    {
        var body = text.Substring(start, end - start);
        var trailer = BuildTrailer(definitions, body, start, end);
        if (trailer.Length == 0)
        {
            return new MarkdownChunk(body, start, end);
        }

        // Later chunks take the definitions first, where a fence left open at the end of the file cannot swallow them; the first chunk keeps its front matter first.
        return start == 0
            ? new MarkdownChunk(body + "\n\n" + trailer, start, end)
            : new MarkdownChunk(trailer + body, start, end) { LeadingLines = trailer.AsSpan().Count('\n') };
    }

    // Definitions declared in other chunks are added so references resolve; a footnote only goes where it is referenced, or every chunk would list it.
    private static string BuildTrailer(List<MarkdownDefinition> definitions, string body, int start, int end)
    {
        if (definitions.Count == 0)
        {
            return string.Empty;
        }

        HashSet<string>? footnoteReferences = null;
        var builder = new StringBuilder();
        foreach (var definition in definitions)
        {
            if (definition.Offset >= start && definition.Offset < end)
            {
                continue;
            }

            if (definition.FootnoteLabel is { } label)
            {
                footnoteReferences ??= CollectFootnoteReferences(body);
                if (!footnoteReferences.Contains(label))
                {
                    continue;
                }
            }

            // A blank line after each one, or a link definition after a footnote would read as the footnote's next line.
            builder.Append(definition.Text).Append("\n\n");
        }

        return builder.ToString();
    }

    /// <summary>Collects every <c>[^label]</c> in the chunk; a match inside code only costs an unused definition, which Markdig drops.</summary>
    private static HashSet<string> CollectFootnoteReferences(string body)
    {
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = body.IndexOf(FootnotePrefix, StringComparison.Ordinal);
        while (index >= 0)
        {
            var labelStart = index + FootnotePrefix.Length;
            var labelEnd = body.AsSpan(labelStart).IndexOfAny(LabelEnd, '\n', '\r');
            if (labelEnd > 0 && body[labelStart + labelEnd] == LabelEnd)
            {
                labels.Add(body.Substring(labelStart, labelEnd));
            }

            index = body.IndexOf(FootnotePrefix, labelStart, StringComparison.Ordinal);
        }

        return labels;
    }
}
