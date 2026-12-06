using Markdig;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Renderers.Html;

namespace cMdViewer.Core.Rendering;

/// <summary>Swaps in the viewer's code block, table, and footnote renderers.</summary>
internal sealed class MarkdownViewerExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        // Rendering-only extension: there are no parsers to register.
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
        if (renderer is not HtmlRenderer htmlRenderer)
        {
            return;
        }

        Wrap<CodeBlockRenderer>(htmlRenderer, inner => new MarkdownCodeBlockRenderer(inner));
        Wrap<HtmlTableRenderer>(htmlRenderer, inner => new MarkdownTableRenderer(inner));
        Wrap<HtmlFootnoteGroupRenderer>(htmlRenderer, _ => new MarkdownFootnoteGroupRenderer());
        Wrap<HtmlFootnoteLinkRenderer>(htmlRenderer, _ => new MarkdownFootnoteLinkRenderer());
    }

    private static void Wrap<TRenderer>(HtmlRenderer renderer, Func<TRenderer, IMarkdownObjectRenderer> createWrapper)
        where TRenderer : class, IMarkdownObjectRenderer
    {
        var inner = renderer.ObjectRenderers.FindExact<TRenderer>()
            ?? throw new InvalidOperationException($"{typeof(TRenderer).Name} is not registered in the pipeline.");
        renderer.ObjectRenderers.Replace<TRenderer>(createWrapper(inner));
    }
}
