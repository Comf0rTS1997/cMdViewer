namespace cMdViewer.Core.Rendering;

/// <summary>Finds the definitions every chunk must see, scanning slices of a large source in parallel and keeping only what a single scan would find.</summary>
internal static class MarkdownDefinitionCollector
{
    private const int MaxDefinitionTrailerChars = 64 * 1024;
    private const int MaxDefinitions = 2000;
    private const int MinSliceChars = 1024 * 1024;
    private const string FootnotePrefix = MarkdownLineSyntax.FootnotePrefix;
    private const string HeadingLineStart = "\n#";
    private const string CrLf = "\r\n";
    private const int LineBreakLength = 1;

    public static List<MarkdownDefinition> Collect(string text) => Collect(text, MinSliceChars, Environment.ProcessorCount);

    /// <summary>Only the first <see cref="MaxDefinitions"/> are shared, and none when they add up to more than <see cref="MaxDefinitionTrailerChars"/>.</summary>
    internal static List<MarkdownDefinition> Collect(string text, int minSliceChars, int maxSlices)
    {
        var starts = SliceStarts(text, minSliceChars, maxSlices);
        var scans = new SliceScan[starts.Count];

        // On a cold start the parallel machinery costs more than scanning a single slice.
        if (scans.Length == 1)
        {
            scans[0] = Scan(text, starts, 0);
        }
        else
        {
            Parallel.For(0, scans.Length, index => scans[index] = Scan(text, starts, index));
        }

        var definitions = Merge(scans, starts, text.Length);
        if (definitions.Count > MaxDefinitions)
        {
            definitions.RemoveRange(MaxDefinitions, definitions.Count - MaxDefinitions);
        }

        return definitions.Sum(definition => definition.Text.Length + 1) > MaxDefinitionTrailerChars ? [] : definitions;
    }

    private static SliceScan Scan(string text, List<int> starts, int index)
    {
        var scan = new SliceScan(text, starts[index]);
        scan.ScanTo(SliceEnd(starts, index, text.Length));
        return scan;
    }

    /// <summary>A slice read as a new document is only right when the exact scan reached its start with nothing open; otherwise the exact scan carries on through it.</summary>
    private static List<MarkdownDefinition> Merge(SliceScan[] scans, List<int> starts, int textLength)
    {
        var definitions = new List<MarkdownDefinition>();
        var exact = scans[0];
        for (var index = 1; index < scans.Length; index++)
        {
            if (exact.IsAtBlockBoundary)
            {
                definitions.AddRange(exact.Definitions);
                exact = scans[index];
                continue;
            }

            exact.ScanTo(SliceEnd(starts, index, textLength));
        }

        definitions.AddRange(exact.Definitions);
        return definitions;
    }

    private static int SliceEnd(List<int> starts, int index, int textLength) => index + 1 < starts.Count ? starts[index + 1] : textLength;

    /// <summary>Slices start just after a heading that follows a blank line, where nothing is usually open, so most of them can be read on their own.</summary>
    private static List<int> SliceStarts(string text, int minSliceChars, int maxSlices)
    {
        var count = Math.Min(maxSlices, text.Length / minSliceChars);
        var starts = new List<int> { 0 };
        for (var index = 1; index < count; index++)
        {
            var start = NextSliceStart(text, Math.Max(starts[^1], (int)((long)text.Length * index / count)));
            if (start < 0)
            {
                break;
            }

            starts.Add(start);
        }

        return starts;
    }

    private static int NextSliceStart(string text, int from)
    {
        var index = text.IndexOf(HeadingLineStart, from, StringComparison.Ordinal);
        while (index >= 0)
        {
            var lineStart = index + 1;
            var lineLength = text.AsSpan(lineStart).IndexOfAny('\r', '\n');
            if (lineLength < 0)
            {
                return -1;
            }

            if (FollowsBlankLine(text, index) && MarkdownLineSyntax.IsAtxHeading(text.AsSpan(lineStart, lineLength)))
            {
                var lineBreak = lineStart + lineLength;
                return lineBreak + (text.AsSpan(lineBreak).StartsWith(CrLf) ? CrLf.Length : LineBreakLength);
            }

            index = text.IndexOf(HeadingLineStart, lineStart, StringComparison.Ordinal);
        }

        return -1;
    }

    /// <summary>True when the line ending at <paramref name="lineBreak"/>, a <c>\n</c>, is empty.</summary>
    private static bool FollowsBlankLine(string text, int lineBreak)
    {
        var lineEnd = lineBreak > 0 && text[lineBreak - 1] == '\r' ? lineBreak - 1 : lineBreak;
        return lineEnd > 0 && text[lineEnd - 1] is '\n' or '\r';
    }

    /// <summary>Scans one slice, or carries the exact scan on through later ones; it keeps no more definitions than could ever be shared.</summary>
    private sealed class SliceScan(string text, int start)
    {
        private readonly MarkdownSourceScanner scanner = new(text, start);
        private bool linkDefinitionRun;
        private int definitionChars;

        public List<MarkdownDefinition> Definitions { get; } = [];

        public bool IsAtBlockBoundary => scanner.IsAtBlockBoundary && !linkDefinitionRun;

        public void ScanTo(int end)
        {
            scanner.End = end;
            while (scanner.MoveNext())
            {
                var line = scanner.Line;

                // Markdig reads link definitions only from the start of a paragraph, so one after other paragraph text is just more text.
                var looksLikeLinkDefinition = MarkdownLineSyntax.IsLinkReferenceDefinition(line);
                var isLinkDefinition = looksLikeLinkDefinition && (!scanner.ContinuesParagraph || linkDefinitionRun);
                linkDefinitionRun = isLinkDefinition && !scanner.InFencedBlock;
                if (scanner.InFencedBlock || !MarkdownLineSyntax.IsDefinition(line, out var separator) || (looksLikeLinkDefinition && !isLinkDefinition))
                {
                    continue;
                }

                // Past either limit later definitions can no longer change what is shared, as long as the one that crossed it is kept.
                if (Definitions.Count >= MaxDefinitions || definitionChars > MaxDefinitionTrailerChars)
                {
                    continue;
                }

                definitionChars += line.Length + 1;
                var footnoteLabel = line.StartsWith(FootnotePrefix) ? line[FootnotePrefix.Length..separator].ToString() : null;
                Definitions.Add(new MarkdownDefinition(line.ToString(), scanner.LineStart, footnoteLabel));
            }
        }
    }
}
