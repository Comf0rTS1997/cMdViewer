namespace cMdViewer.Editor;

/// <summary>Splits one Markdown source line into colored spans in a single pass; it knows no document, only the fence the line starts in.</summary>
internal static class MarkdownEditorLineScanner
{
    // A longer line is colored up to here only, so a pathological line never makes the scan quadratic.
    internal const int MaxScannedChars = 4096;

    private const int MaxIndent = 3;
    private const int MinFenceLength = 3;
    private const int MinRuleLength = 3;
    private const int MaxHeadingLevel = 6;
    private const int MaxOrderedMarkerDigits = 9;
    private const int MaxEmphasisLength = 2;
    private const char Backtick = '`';
    private const char Tilde = '~';

    /// <summary>Appends the line's spans to <paramref name="spans"/> and returns the fence the next line starts in.</summary>
    public static MarkdownEditorFence Scan(ReadOnlySpan<char> line, MarkdownEditorFence fence, List<MarkdownEditorSpan> spans)
    {
        var scanned = Clip(line);
        if (fence.IsOpen)
        {
            return ScanInsideFence(scanned, fence, spans);
        }

        if (TryOpenFence(scanned, out var opened))
        {
            spans.Add(new MarkdownEditorSpan(0, scanned.Length, MarkdownEditorSpanKind.Fence));
            return opened;
        }

        ScanBlock(scanned, spans);
        return MarkdownEditorFence.None;
    }

    /// <summary>The fence state after a line, for callers that only follow the fences and need no spans.</summary>
    public static MarkdownEditorFence Advance(ReadOnlySpan<char> line, MarkdownEditorFence fence)
    {
        var scanned = Clip(line);
        if (!fence.IsOpen)
        {
            return TryOpenFence(scanned, out var opened) ? opened : MarkdownEditorFence.None;
        }

        return Closes(scanned, fence) ? MarkdownEditorFence.None : fence;
    }

    private static ReadOnlySpan<char> Clip(ReadOnlySpan<char> line) => line.Length > MaxScannedChars ? line[..MaxScannedChars] : line;

    private static MarkdownEditorFence ScanInsideFence(ReadOnlySpan<char> line, MarkdownEditorFence fence, List<MarkdownEditorSpan> spans)
    {
        var closes = Closes(line, fence);
        spans.Add(new MarkdownEditorSpan(0, line.Length, closes ? MarkdownEditorSpanKind.Fence : MarkdownEditorSpanKind.FencedCode));
        return closes ? MarkdownEditorFence.None : fence;
    }

    private static bool TryOpenFence(ReadOnlySpan<char> line, out MarkdownEditorFence fence)
    {
        fence = MarkdownEditorFence.None;
        var start = IndentOf(line);
        if (start < 0 || start >= line.Length || (line[start] != Backtick && line[start] != Tilde))
        {
            return false;
        }

        var marker = line[start];
        var length = RunLength(line, start, marker);
        if (length < MinFenceLength)
        {
            return false;
        }

        // The info string of a backtick fence may not hold a backtick, or it would be a code span.
        if (marker == Backtick && line[(start + length)..].Contains(Backtick))
        {
            return false;
        }

        fence = new MarkdownEditorFence(marker, length);
        return true;
    }

    private static bool Closes(ReadOnlySpan<char> line, MarkdownEditorFence fence)
    {
        var start = IndentOf(line);
        if (start < 0 || start >= line.Length || line[start] != fence.Marker)
        {
            return false;
        }

        var length = RunLength(line, start, fence.Marker);
        return length >= fence.Length && line[(start + length)..].IsWhiteSpace();
    }

    private static void ScanBlock(ReadOnlySpan<char> line, List<MarkdownEditorSpan> spans)
    {
        var start = IndentOf(line);
        if (start < 0)
        {
            // Four spaces make code at the start of a block, but they are a nested list's indent too, so its marker is still found.
            ScanInline(line, ScanPrefix(line, line.Length - line.TrimStart(' ').Length, spans), spans);
            return;
        }

        if (start >= line.Length)
        {
            ScanInline(line, 0, spans);
            return;
        }

        var rest = line[start..];
        if (IsHeading(rest) || IsSetextUnderline(rest))
        {
            spans.Add(new MarkdownEditorSpan(0, line.Length, MarkdownEditorSpanKind.Heading));
            return;
        }

        if (IsRule(rest))
        {
            spans.Add(new MarkdownEditorSpan(0, line.Length, MarkdownEditorSpanKind.Rule));
            return;
        }

        ScanInline(line, ScanPrefix(line, start, spans), spans);
    }

    // Quote markers and a list marker are colored; the result is where the line's own text begins after them.
    private static int ScanPrefix(ReadOnlySpan<char> line, int start, List<MarkdownEditorSpan> spans)
    {
        var position = start;
        while (position < line.Length && line[position] == '>')
        {
            spans.Add(new MarkdownEditorSpan(position, 1, MarkdownEditorSpanKind.Quote));
            position++;
            if (position < line.Length && line[position] == ' ')
            {
                position++;
            }
        }

        var indent = position;
        while (indent < line.Length && line[indent] is ' ' or '\t')
        {
            indent++;
        }

        var markerLength = ListMarkerLength(line[indent..]);
        if (markerLength > 0)
        {
            spans.Add(new MarkdownEditorSpan(indent, markerLength, MarkdownEditorSpanKind.ListMarker));
            return indent + markerLength;
        }

        return position;
    }

    // A bullet, or "12." or "12)", followed by a space; the length counts the marker without that space.
    private static int ListMarkerLength(ReadOnlySpan<char> text)
    {
        if (text.Length < 2)
        {
            return 0;
        }

        if (text[0] is '-' or '*' or '+')
        {
            return text[1] == ' ' ? 1 : 0;
        }

        var digits = 0;
        while (digits < text.Length && digits <= MaxOrderedMarkerDigits && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }

        var hasMarker = digits is > 0 and <= MaxOrderedMarkerDigits
            && digits + 1 < text.Length
            && text[digits] is '.' or ')'
            && text[digits + 1] == ' ';
        return hasMarker ? digits + 1 : 0;
    }

    private static bool IsHeading(ReadOnlySpan<char> rest)
    {
        var level = RunLength(rest, 0, '#');
        return level is > 0 and <= MaxHeadingLevel && (level == rest.Length || rest[level] is ' ' or '\t');
    }

    private static bool IsSetextUnderline(ReadOnlySpan<char> rest)
    {
        var length = RunLength(rest, 0, '=');
        return length > 0 && rest[length..].IsWhiteSpace();
    }

    private static bool IsRule(ReadOnlySpan<char> rest)
    {
        if (rest[0] is not ('-' or '*' or '_'))
        {
            return false;
        }

        var count = 0;
        foreach (var character in rest)
        {
            if (character == rest[0])
            {
                count++;
            }
            else if (character is not (' ' or '\t'))
            {
                return false;
            }
        }

        return count >= MinRuleLength;
    }

    private static void ScanInline(ReadOnlySpan<char> line, int from, List<MarkdownEditorSpan> spans)
    {
        var position = from;
        while (position < line.Length)
        {
            var end = line[position] switch
            {
                Backtick => ScanCodeSpan(line, position, spans),
                '*' or '_' => ScanEmphasis(line, position, spans),
                '[' or '!' => ScanLink(line, position, spans),
                '<' => ScanHtml(line, position, spans),
                _ => position,
            };

            position = end > position ? end : position + 1;
        }
    }

    private static int ScanCodeSpan(ReadOnlySpan<char> line, int position, List<MarkdownEditorSpan> spans)
    {
        var length = RunLength(line, position, Backtick);
        var search = position + length;
        while (search < line.Length)
        {
            var next = line[search..].IndexOf(Backtick);
            if (next < 0)
            {
                break;
            }

            var closeStart = search + next;
            var closeLength = RunLength(line, closeStart, Backtick);
            if (closeLength == length)
            {
                var end = closeStart + closeLength;
                spans.Add(new MarkdownEditorSpan(position, end - position, MarkdownEditorSpanKind.CodeSpan));
                return end;
            }

            search = closeStart + closeLength;
        }

        // Without a closing run of the same length the ticks are plain text.
        return position + length;
    }

    private static int ScanEmphasis(ReadOnlySpan<char> line, int position, List<MarkdownEditorSpan> spans)
    {
        var marker = line[position];
        var run = RunLength(line, position, marker);
        var length = Math.Min(run, MaxEmphasisLength);
        var contentStart = position + length;
        var isOpening = contentStart < line.Length && !char.IsWhiteSpace(line[contentStart]);

        // An underscore inside a word, as in snake_case, is not emphasis.
        var insideWord = marker == '_' && position > 0 && char.IsLetterOrDigit(line[position - 1]);
        if (!isOpening || insideWord)
        {
            return position + run;
        }

        var close = FindClosingMarker(line, contentStart, marker, length);
        if (close < 0)
        {
            return position + run;
        }

        var kind = length == MaxEmphasisLength ? MarkdownEditorSpanKind.Strong : MarkdownEditorSpanKind.Emphasis;
        spans.Add(new MarkdownEditorSpan(position, close + length - position, kind));
        return close + length;
    }

    private static int FindClosingMarker(ReadOnlySpan<char> line, int from, char marker, int length)
    {
        var search = from;
        while (search < line.Length)
        {
            var next = line[search..].IndexOf(marker);
            if (next < 0)
            {
                return -1;
            }

            var closeStart = search + next;
            var run = RunLength(line, closeStart, marker);
            var followsText = closeStart > from && !char.IsWhiteSpace(line[closeStart - 1]);
            if (run >= length && followsText)
            {
                return closeStart;
            }

            search = closeStart + run;
        }

        return -1;
    }

    private static int ScanLink(ReadOnlySpan<char> line, int position, List<MarkdownEditorSpan> spans)
    {
        var textStart = line[position] == '!' ? position + 1 : position;
        if (textStart >= line.Length || line[textStart] != '[')
        {
            return position;
        }

        var textEnd = line[(textStart + 1)..].IndexOf(']');
        if (textEnd < 0)
        {
            return position;
        }

        var targetStart = textStart + 1 + textEnd + 1;
        if (targetStart >= line.Length || line[targetStart] is not ('(' or '['))
        {
            return position;
        }

        var closer = line[targetStart] == '(' ? ')' : ']';
        var targetEnd = line[(targetStart + 1)..].IndexOf(closer);
        if (targetEnd < 0)
        {
            return position;
        }

        var end = targetStart + 1 + targetEnd + 1;
        spans.Add(new MarkdownEditorSpan(position, targetStart - position, MarkdownEditorSpanKind.LinkText));
        spans.Add(new MarkdownEditorSpan(targetStart, end - targetStart, MarkdownEditorSpanKind.LinkTarget));
        return end;
    }

    private static int ScanHtml(ReadOnlySpan<char> line, int position, List<MarkdownEditorSpan> spans)
    {
        var next = position + 1;
        var startsTag = next < line.Length && (char.IsAsciiLetter(line[next]) || line[next] is '/' or '!');
        if (!startsTag)
        {
            return position;
        }

        var close = line[next..].IndexOf('>');
        if (close < 0)
        {
            return position;
        }

        var end = next + close + 1;
        spans.Add(new MarkdownEditorSpan(position, end - position, MarkdownEditorSpanKind.HtmlTag));
        return end;
    }

    /// <summary>Leading spaces of a line, or -1 when there are more than a block may be indented by.</summary>
    private static int IndentOf(ReadOnlySpan<char> line)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ')
        {
            indent++;
        }

        return indent > MaxIndent ? -1 : indent;
    }

    private static int RunLength(ReadOnlySpan<char> text, int start, char character)
    {
        var length = 0;
        while (start + length < text.Length && text[start + length] == character)
        {
            length++;
        }

        return length;
    }
}
