using static cMdViewer.Core.Rendering.MarkdownLineSyntax;

namespace cMdViewer.Core.Rendering;

/// <summary>Walks Markdown source line by line, tracking the blocks a chunk boundary must never fall inside.</summary>
internal sealed class MarkdownSourceScanner
{
    private const int MaxListMarkerSpacing = 4;
    private const int FirstOrderedNumber = 1;
    private const char QuoteMarker = '>';
    private const int LineBreakLength = 1;
    private const int CrLfLength = 2;

    private readonly string text;

    // Content columns of the open list items, outermost first.
    private readonly List<int> listItems = [];
    private readonly List<OpenContainer> containers = [];
    private int position;
    private int lineLength;
    private bool inFrontMatter;
    private char fenceCharacter;
    private int fenceLength;
    private MarkdownHtmlBlockKind htmlBlock;

    // The list item column a fence or HTML block was opened at; the block ends with that item.
    private int rawBlockIndent;
    private bool inDefinition;
    private bool emptyItemOpen;

    // Markdig still treats a top-level paragraph as the previous block after blank lines, which turns a later empty list marker into text.
    private bool lastBlockIsParagraph;
    private bool paragraphOpen;
    private bool paragraphBeforeBlank;

    public MarkdownSourceScanner(string text)
        : this(text, 0)
    {
    }

    /// <summary>Starts at <paramref name="start"/>, a line start, as if a document without front matter began there unless it is the text's start.</summary>
    public MarkdownSourceScanner(string text, int start)
    {
        this.text = text;
        position = start;
        End = text.Length;
        inFrontMatter = start == 0 && HasFrontMatter(text);
    }

    /// <summary>Offset of the current line's first character.</summary>
    public int LineStart { get; private set; }

    /// <summary>The line start where <see cref="MoveNext"/> stops; the end of the text unless a caller scans only part of it.</summary>
    public int End { get; set; }

    /// <summary>True when nothing is open that could change how the next line reads, so a scanner started at the next line would read it the same.</summary>
    public bool IsAtBlockBoundary =>
        !inFrontMatter
        && !InRawBlock
        && listItems.Count == 0
        && containers.Count == 0
        && !inDefinition
        && !emptyItemOpen
        && !lastBlockIsParagraph
        && !paragraphOpen
        && !paragraphBeforeBlank;

    /// <summary>True when the current line is inside (or delimits) a block whose lines are not Markdown: front matter, fenced code, math, or raw HTML.</summary>
    public bool InFencedBlock { get; private set; }

    /// <summary>True when the current line is inside (or delimits) a <c>:::</c> custom container or a definition list item, which a split would break apart.</summary>
    public bool InContainer { get; private set; }

    /// <summary>True when paragraph text was open before the current line, so the line could only continue it unless it opens a block.</summary>
    public bool ContinuesParagraph { get; private set; }

    public ReadOnlySpan<char> Line => text.AsSpan(LineStart, lineLength);

    private bool InRawBlock => fenceLength > 0 || htmlBlock != MarkdownHtmlBlockKind.None;

    private int ItemIndent => listItems.Count > 0 ? listItems[^1] : 0;

    public bool MoveNext()
    {
        if (position >= End)
        {
            return false;
        }

        LineStart = position;
        var rest = text.AsSpan(position);
        var end = rest.IndexOfAny('\r', '\n');
        lineLength = end < 0 ? rest.Length : end;
        position += lineLength;
        if (end >= 0)
        {
            // Markdig, like CommonMark, accepts \n, \r\n and a lone \r as line endings.
            var isCrLf = rest[end] == '\r' && end + 1 < rest.Length && rest[end + 1] == '\n';
            position += isCrLf ? CrLfLength : LineBreakLength;
        }

        Classify(Line);
        return true;
    }

    private void Classify(ReadOnlySpan<char> line)
    {
        ContinuesParagraph = paragraphOpen;
        if (inFrontMatter)
        {
            InFencedBlock = true;
            inFrontMatter = LineStart == 0 || !IsFrontMatterEnd(line);
            return;
        }

        var indent = Indentation(line, out var content);
        var isBlank = content.IsWhiteSpace();
        InContainer = containers.Count > 0 || inDefinition;
        if (!isBlank)
        {
            EndOutdentedListItems(indent, content);
        }

        // A container's closing fence wins over everything open inside it, including a fence or HTML block.
        if (TryCloseContainer(indent, content))
        {
            InFencedBlock = false;
            lastBlockIsParagraph = false;
            return;
        }

        if (InRawBlock)
        {
            InFencedBlock = true;
            lastBlockIsParagraph = false;
            if (RawBlockEnds(line, indent - rawBlockIndent, content))
            {
                CloseRawBlock();
            }

            return;
        }

        InFencedBlock = false;
        if (isBlank)
        {
            // List items run on across blank lines; paragraphs and Markdig's definition items do not.
            paragraphBeforeBlank = paragraphOpen;
            paragraphOpen = false;
            inDefinition = false;

            // A list item may start with at most one blank line, so one still empty here has ended.
            if (emptyItemOpen)
            {
                listItems.RemoveAt(listItems.Count - 1);
                emptyItemOpen = false;
            }

            return;
        }

        ClassifyMarkdownLine(indent, content);
        lastBlockIsParagraph = paragraphOpen && listItems.Count == 0;
    }

    /// <summary>A line indented less than the open list item ends it, with every block opened inside it; lazy paragraph text does not.</summary>
    private void EndOutdentedListItems(int indent, ReadOnlySpan<char> content)
    {
        if (indent >= ItemIndent || (paragraphOpen && !StartsBlock(indent, content)))
        {
            return;
        }

        while (indent < ItemIndent)
        {
            listItems.RemoveAt(listItems.Count - 1);
        }

        if (rawBlockIndent > ItemIndent)
        {
            CloseRawBlock();
        }

        containers.RemoveAll(container => container.ListDepth > listItems.Count);
    }

    private void ClassifyMarkdownLine(int indent, ReadOnlySpan<char> content)
    {
        var termAbove = paragraphOpen || paragraphBeforeBlank;
        paragraphBeforeBlank = false;
        emptyItemOpen = false;
        if (indent < ItemIndent)
        {
            // Lazy continuation of a paragraph inside the list item.
            return;
        }

        var offset = ItemIndent;
        var relativeIndent = indent - offset;
        if (termAbove && relativeIndent <= MaxBlockIndent && IsDefinitionMarker(indent, content))
        {
            // Markdig keeps a definition item open over every following line up to a blank one, headings included.
            inDefinition = true;
            InContainer = true;
            paragraphOpen = true;
            return;
        }

        if (relativeIndent <= MaxBlockIndent && TryListMarker(content, indent, out var itemContent, out var itemIndent))
        {
            listItems.Add(itemIndent);
            offset = itemIndent;
            var spacing = Indentation(itemContent, out content);
            relativeIndent = spacing > MaxListMarkerSpacing ? spacing - 1 : 0;
            paragraphOpen = false;
            emptyItemOpen = content.IsWhiteSpace();
        }

        if (relativeIndent > MaxBlockIndent)
        {
            // Indented code, unless it continues a paragraph.
            return;
        }

        if (TryOpenRawBlock(content) || TryOpenContainer(indent, content, termAbove))
        {
            rawBlockIndent = offset;
            InFencedBlock = InRawBlock;
            InContainer = containers.Count > 0 || inDefinition;
            paragraphOpen = false;
            return;
        }

        paragraphOpen = LeavesParagraphOpen(content);
    }

    /// <summary>Only paragraph text matters here: it decides whether a lone HTML tag, a list marker, or a definition may follow.</summary>
    private bool LeavesParagraphOpen(ReadOnlySpan<char> content)
    {
        var quoted = content.TrimStart([QuoteMarker, ' ', '\t']);
        if (quoted.IsWhiteSpace() || IsAtxHeading(quoted) || IsThematicBreak(quoted) || IsFenceOpener(quoted, out _, out _))
        {
            return false;
        }

        // An abbreviation definition is a block of its own; link definitions, by contrast, are read out of paragraph text.
        if (IsAbbreviationDefinition(quoted))
        {
            return false;
        }

        return !(paragraphOpen && IsSetextUnderline(quoted));
    }

    /// <summary>True when the line would open a block of its own, so it cannot be a lazy continuation of a paragraph.</summary>
    private bool StartsBlock(int indent, ReadOnlySpan<char> content) =>
        indent <= MaxBlockIndent
        && (content[0] == QuoteMarker
            || IsAtxHeading(content)
            || IsThematicBreak(content)
            || TryListMarker(content, indent, out _, out _)
            || IsFenceOpener(content, out _, out _)
            || MarkdownHtmlBlock.Start(content, paragraphOpen) != MarkdownHtmlBlockKind.None
            || (indent == 0 && RunLength(content, ContainerFenceCharacter) >= MinFenceLength));

    private bool TryOpenRawBlock(ReadOnlySpan<char> content)
    {
        if (IsFenceOpener(content, out fenceCharacter, out fenceLength))
        {
            return true;
        }

        fenceLength = 0;
        htmlBlock = MarkdownHtmlBlock.Start(content, paragraphOpen);
        if (htmlBlock == MarkdownHtmlBlockKind.None)
        {
            return false;
        }

        if (htmlBlock != MarkdownHtmlBlockKind.UntilBlankLine && MarkdownHtmlBlock.Ends(htmlBlock, content))
        {
            htmlBlock = MarkdownHtmlBlockKind.None;
        }

        return true;
    }

    private bool RawBlockEnds(ReadOnlySpan<char> line, int relativeIndent, ReadOnlySpan<char> content) =>
        fenceLength == 0
            ? MarkdownHtmlBlock.Ends(htmlBlock, line)
            : relativeIndent <= MaxBlockIndent && IsFenceClose(content, fenceCharacter, fenceLength);

    private void CloseRawBlock()
    {
        fenceLength = 0;
        htmlBlock = MarkdownHtmlBlockKind.None;
        rawBlockIndent = 0;
    }

    private bool TryOpenContainer(int indent, ReadOnlySpan<char> content, bool termAbove)
    {
        var length = RunLength(content, ContainerFenceCharacter);

        // Markdig reads an indented colon line just after a paragraph as definition or paragraph text instead.
        if (length < MinFenceLength || (termAbove && indent > 0))
        {
            return false;
        }

        containers.Add(new OpenContainer(length, ItemIndent, listItems.Count));
        return true;
    }

    /// <summary>Closes the outermost container the fence is long enough for, with every block, list, and container opened inside it.</summary>
    private bool TryCloseContainer(int indent, ReadOnlySpan<char> content)
    {
        if (containers.Count == 0)
        {
            return false;
        }

        var length = RunLength(content, ContainerFenceCharacter);
        if (length < MinFenceLength || !content[length..].IsWhiteSpace())
        {
            return false;
        }

        var outermost = containers.FindIndex(container => container.FenceLength <= length && indent - container.ItemIndent <= MaxBlockIndent);
        if (outermost < 0)
        {
            return false;
        }

        listItems.RemoveRange(containers[outermost].ListDepth, listItems.Count - containers[outermost].ListDepth);
        containers.RemoveRange(outermost, containers.Count - outermost);
        emptyItemOpen = false;
        CloseRawBlock();
        inDefinition = false;
        paragraphOpen = false;
        return true;
    }

    /// <summary>Recognises a list marker and returns the item's content and the column its continuation lines must reach.</summary>
    private bool TryListMarker(ReadOnlySpan<char> content, int indent, out ReadOnlySpan<char> itemContent, out int itemIndent)
    {
        itemContent = default;
        itemIndent = 0;
        var markerWidth = ListMarkerWidth(content, out var number);
        if (markerWidth == 0 || IsThematicBreak(content) || (markerWidth < content.Length && content[markerWidth] is not (' ' or '\t')))
        {
            return false;
        }

        itemContent = content[markerWidth..];
        var spacing = Indentation(itemContent, out var afterSpacing);
        var isEmpty = afterSpacing.IsWhiteSpace();

        // Only a non-empty item, and an ordered one only when it starts at 1, may start a new list inside a paragraph; a sibling item always may.
        var startsNewList = listItems.Count == 0 || indent >= ItemIndent;
        if (paragraphOpen && startsNewList && (isEmpty || number > FirstOrderedNumber || number == 0))
        {
            return false;
        }

        if (lastBlockIsParagraph && startsNewList && isEmpty)
        {
            return false;
        }

        // A blank item, or one starting with indented code, continues one column after the marker.
        itemIndent = indent + markerWidth + (isEmpty || spacing > MaxListMarkerSpacing ? 1 : spacing);
        return true;
    }

    /// <summary>An open <c>:::</c> container: its fence length, the list item column it sits in, and how many list items were open around it.</summary>
    private readonly record struct OpenContainer(int FenceLength, int ItemIndent, int ListDepth);
}
