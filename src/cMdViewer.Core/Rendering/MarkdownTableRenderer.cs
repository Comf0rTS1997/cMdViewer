using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Renderers.Html;

namespace cMdViewer.Core.Rendering;

/// <summary>Wraps tables in a scroll container so wide tables never stretch the page.</summary>
internal sealed class MarkdownTableRenderer : HtmlObjectRenderer<Table>
{
    private readonly IMarkdownObjectRenderer innerRenderer;

    public MarkdownTableRenderer(IMarkdownObjectRenderer innerRenderer)
    {
        this.innerRenderer = innerRenderer;
    }

    protected override void Write(HtmlRenderer renderer, Table table)
    {
        if (!renderer.EnableHtmlForBlock)
        {
            innerRenderer.Write(renderer, table);
            return;
        }

        renderer.EnsureLine();
        renderer.WriteLine("<div class=\"table-wrap\">");
        innerRenderer.Write(renderer, table);
        renderer.WriteLine("</div>");
    }
}
