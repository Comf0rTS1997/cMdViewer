using Markdig;
using Markdig.Extensions.MediaLinks;

namespace cMdViewer.Core.Rendering;

/// <summary>Builds the Markdig pipeline with every syntax extension the viewer supports.</summary>
internal static class MarkdownPipelineFactory
{
    public static MarkdownPipeline Create()
    {
        // With no known video site, a link to one is never turned into an embedded player that would load from the web.
        var media = new MediaOptions();
        media.Hosts.Clear();

        var builder = new MarkdownPipelineBuilder()
            .UseAlertBlocks()
            .UseAbbreviations()
            .UseCitations()
            .UseCustomContainers()
            .UseDefinitionLists()
            .UseEmphasisExtras()
            .UseFigures()
            .UseFooters()
            .UseFootnotes()
            .UseGridTables()
            .UseMathematics()
            .UseMediaLinks(media)
            .UsePipeTables()
            .UseListExtras()
            .UseTaskLists()
            .UseAutoLinks()
            .UseEmojiAndSmiley(false)
            .UseYamlFrontMatter()
            .UseGenericAttributes();

        // Added last so the table renderer it wraps is already registered.
        builder.Extensions.Add(new MarkdownViewerExtension());
        return builder.Build();
    }
}
