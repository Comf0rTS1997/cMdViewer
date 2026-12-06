using System.Text.RegularExpressions;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace cMdViewer.Core.Rendering;

/// <summary>Counts the raw HTML containers, such as an open details block, that the blocks rendered so far left unclosed.</summary>
internal sealed partial class MarkdownHtmlNesting
{
    private const string CloseGroup = "close";
    private const string SelfClosingGroup = "selfClosing";

    public int Depth { get; private set; }

    /// <summary>Counts a top-level block's raw HTML; script, style, comment, and similar blocks hold no elements that stay open.</summary>
    public void Track(Block block)
    {
        switch (block)
        {
            case HtmlBlock { Type: HtmlBlockType.InterruptingBlock or HtmlBlockType.NonInterruptingBlock } html:
                Count(html.Lines.ToString());
                break;
            case LeafBlock { Inline: { } inline }:
                foreach (var tag in inline.Descendants<HtmlInline>())
                {
                    Count(tag.Tag);
                }

                break;
        }
    }

    private void Count(string html)
    {
        foreach (Match match in ContainerTagPattern().Matches(CommentPattern().Replace(html, string.Empty)))
        {
            if (match.Groups[SelfClosingGroup].Success)
            {
                continue;
            }

            // A stray closing tag cannot close what an earlier chunk opened, so the count never drops below zero.
            Depth = match.Groups[CloseGroup].Success ? Math.Max(0, Depth - 1) : Depth + 1;
        }
    }

    [GeneratedRegex(
        @"<(?<close>/)?(?:details|div|section|article|aside|header|footer|nav|main|figure|center|blockquote|table)(?=[\s/>])[^>]*?(?<selfClosing>/)?>",
        RegexOptions.IgnoreCase)]
    private static partial Regex ContainerTagPattern();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex CommentPattern();
}
