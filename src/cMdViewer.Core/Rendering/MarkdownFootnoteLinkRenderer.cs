using Markdig.Extensions.Footnotes;
using Markdig.Renderers;

namespace cMdViewer.Core.Rendering;

/// <summary>Writes footnote references and back links like Markdig does, but with the chunk's id prefix.</summary>
internal sealed class MarkdownFootnoteLinkRenderer : HtmlFootnoteLinkRenderer
{
    protected override void Write(HtmlRenderer renderer, FootnoteLink link)
    {
        var prefix = MarkdownFootnoteIds.PrefixOf(link.Footnote.Parent as FootnoteGroup);
        if (link.IsBackLink)
        {
            renderer.Write($"<a href=\"#fnref:{prefix}{link.Index}\" class=\"{FootnoteBackLinkClass}\">{BackLinkString}</a>");
            return;
        }

        var order = link.Footnote.Order;
        renderer.Write($"<a id=\"fnref:{prefix}{link.Index}\" href=\"#fn:{prefix}{order}\" class=\"{FootnoteLinkClass}\"><sup>{order}</sup></a>");
    }
}
