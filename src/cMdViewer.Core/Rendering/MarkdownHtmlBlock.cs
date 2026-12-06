using System.Text.RegularExpressions;

namespace cMdViewer.Core.Rendering;

/// <summary>The CommonMark HTML block kinds, named by how each one ends.</summary>
internal enum MarkdownHtmlBlockKind
{
    None,
    RawText,
    Comment,
    ProcessingInstruction,
    Declaration,
    CData,
    UntilBlankLine,
}

/// <summary>Recognises the lines that open and close CommonMark HTML blocks, whose content is never Markdown.</summary>
internal static partial class MarkdownHtmlBlock
{
    private const string DeclarationStart = "<!";
    private const string CommentEnd = "-->";
    private const string ProcessingInstructionEnd = "?>";
    private const string DeclarationEnd = ">";
    private const string CDataEnd = "]]>";

    private static readonly string[] RawTextEnds = ["</pre>", "</script>", "</style>", "</textarea>"];

    /// <summary>Returns the kind of HTML block the line opens; <paramref name="paragraphOpen"/> matters because a lone tag cannot interrupt a paragraph.</summary>
    public static MarkdownHtmlBlockKind Start(ReadOnlySpan<char> content, bool paragraphOpen)
    {
        if (content.IsEmpty || content[0] != '<')
        {
            return MarkdownHtmlBlockKind.None;
        }

        if (RawTextStartPattern().IsMatch(content))
        {
            return MarkdownHtmlBlockKind.RawText;
        }

        if (content.StartsWith("<!--"))
        {
            return MarkdownHtmlBlockKind.Comment;
        }

        if (content.StartsWith("<?"))
        {
            return MarkdownHtmlBlockKind.ProcessingInstruction;
        }

        if (content.StartsWith("<![CDATA["))
        {
            return MarkdownHtmlBlockKind.CData;
        }

        if (content.Length > DeclarationStart.Length && content.StartsWith(DeclarationStart) && char.IsAsciiLetter(content[DeclarationStart.Length]))
        {
            return MarkdownHtmlBlockKind.Declaration;
        }

        if (BlockTagStartPattern().IsMatch(content) || (!paragraphOpen && LoneTagPattern().IsMatch(content)))
        {
            return MarkdownHtmlBlockKind.UntilBlankLine;
        }

        return MarkdownHtmlBlockKind.None;
    }

    /// <summary>True when <paramref name="line"/> closes a block of the given kind; the opening line itself may close it too.</summary>
    public static bool Ends(MarkdownHtmlBlockKind kind, ReadOnlySpan<char> line) => kind switch
    {
        MarkdownHtmlBlockKind.RawText => ContainsAny(line, RawTextEnds),
        MarkdownHtmlBlockKind.Comment => line.Contains(CommentEnd, StringComparison.Ordinal),
        MarkdownHtmlBlockKind.ProcessingInstruction => line.Contains(ProcessingInstructionEnd, StringComparison.Ordinal),
        MarkdownHtmlBlockKind.Declaration => line.Contains(DeclarationEnd, StringComparison.Ordinal),
        MarkdownHtmlBlockKind.CData => line.Contains(CDataEnd, StringComparison.Ordinal),
        // Markdig ends these at an empty line only; a line of spaces does not count.
        MarkdownHtmlBlockKind.UntilBlankLine => line.IsEmpty,
        _ => true,
    };

    private static bool ContainsAny(ReadOnlySpan<char> line, string[] markers)
    {
        foreach (var marker in markers)
        {
            if (line.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^<(?:pre|script|style|textarea)(?:[ \t>]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex RawTextStartPattern();

    [GeneratedRegex(
        @"^</?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:[ \t>]|/>|$)",
        RegexOptions.IgnoreCase)]
    private static partial Regex BlockTagStartPattern();

    // A complete open or closing tag alone on its line (CommonMark HTML block type 7).
    [GeneratedRegex(
        @"^(?:<[A-Za-z][A-Za-z0-9-]*(?:[ \t]+[A-Za-z_:][A-Za-z0-9_.:-]*(?:[ \t]*=[ \t]*(?:[^ \t""'=<>`]+|'[^']*'|""[^""]*""))?)*[ \t]*/?>|</[A-Za-z][A-Za-z0-9-]*[ \t]*>)[ \t]*$")]
    private static partial Regex LoneTagPattern();
}
