using Markdig.Extensions.Footnotes;
using Markdig.Renderers;

namespace cMdViewer.Core.Rendering;

/// <summary>Writes the footnote list like Markdig does, but with the chunk's id prefix and nothing at all when no footnote is referenced.</summary>
internal sealed class MarkdownFootnoteGroupRenderer : HtmlFootnoteGroupRenderer
{
    protected override void Write(HtmlRenderer renderer, FootnoteGroup footnotes)
    {
        if (footnotes.Count == 0)
        {
            return;
        }

        var prefix = MarkdownFootnoteIds.PrefixOf(footnotes);
        renderer.EnsureLine();
        renderer.WriteLine($"<div class=\"{GroupClass}\">");
        renderer.WriteLine("<hr />");
        renderer.WriteLine("<ol>");
        foreach (var footnote in footnotes.OfType<Footnote>())
        {
            renderer.WriteLine($"<li id=\"fn:{prefix}{footnote.Order}\">");
            renderer.WriteChildren(footnote);
            renderer.WriteLine("</li>");
        }

        renderer.WriteLine("</ol>");
        renderer.WriteLine("</div>");
    }
}
