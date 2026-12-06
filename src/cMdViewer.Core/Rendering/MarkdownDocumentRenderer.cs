using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace cMdViewer.Core.Rendering;

/// <summary>Renders Markdown chunk by chunk into small sections the viewer can insert progressively.</summary>
public sealed class MarkdownDocumentRenderer : IMarkdownDocumentRenderer
{
    // Sections let the viewer paint the first screen early and skip layout of off-screen content.
    private const int SectionSoftLimit = 16 * 1024;
    private const int SectionHardLimit = 64 * 1024;

    // Bounds a section held open by a raw HTML container that is never closed.
    internal const int OpenHtmlSectionLimit = 1024 * 1024;
    private const string LoadingAttribute = "loading";
    private const string LazyLoading = "lazy";
    private const string ChunkIdPrefix = "c";
    private const char LineFeed = '\n';

    // Marks a render whose headings are not given source lines, which no real base can equal.
    private const int UnknownLineBase = int.MinValue;

    private readonly MarkdownPipeline pipeline = MarkdownPipelineFactory.Create();
    private readonly int targetChunkChars;
    private readonly int hardChunkChars;

    public MarkdownDocumentRenderer()
        : this(MarkdownChunker.TargetChunkChars, MarkdownChunker.HardChunkChars)
    {
    }

    internal MarkdownDocumentRenderer(int targetChunkChars, int hardChunkChars)
    {
        this.targetChunkChars = targetChunkChars;
        this.hardChunkChars = hardChunkChars;
    }

    public IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken)
    {
        var slugger = new HeadingSlugger();
        var chunkIndex = 0;
        var lineBase = 0;
        var counted = 0;
        foreach (var chunk in MarkdownChunker.Split(markdown, targetChunkChars, hardChunkChars))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = ParseChunk(chunk, chunkIndex);
            chunkIndex++;

            // Chunks follow each other in the text, so each only counts the lines between the last one and itself.
            lineBase += markdown.AsSpan(counted, chunk.StartOffset - counted).Count(LineFeed);
            counted = chunk.StartOffset;
            foreach (var section in RenderChunk(document, chunk, markdown.Length, lineBase - chunk.LeadingLines, slugger.Create, cancellationToken))
            {
                yield return section;
            }
        }
    }

    /// <summary>Indexes a very large document so its chunks can be rendered one at a time, on demand, with the heading ids <see cref="Render"/> would give them.</summary>
    public MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken) =>
        MarkdownWindowedDocument.Open(markdown, this, targetChunkChars, hardChunkChars, cancellationToken);

    internal MarkdownDocument ParseChunk(MarkdownChunk chunk, int chunkIndex)
    {
        var document = Markdig.Markdown.Parse(chunk.Text, pipeline);

        // Footnote numbers restart in every chunk, so later chunks prefix their footnote ids to keep them unique.
        if (chunkIndex > 0)
        {
            MarkdownFootnoteIds.SetPrefix(document, $"{ChunkIdPrefix}{chunkIndex}-");
        }

        return document;
    }

    /// <summary>Renders a whole chunk as one string, which is what <see cref="Render"/> yields for it once its sections are joined.</summary>
    internal string RenderChunkHtml(MarkdownDocument document, Func<string, string> headingId, List<MarkdownHeading> headings, CancellationToken cancellationToken)
    {
        var writer = new StringWriter();
        RenderBlocks(document, writer, headingId, headings, cancellationToken);
        return writer.ToString();
    }

    /// <summary>Writes a whole chunk's HTML to any writer, so a caller that only wants a digest of it never has to hold the markup.</summary>
    internal void RenderBlocks(MarkdownDocument document, TextWriter writer, Func<string, string> headingId, List<MarkdownHeading> headings, CancellationToken cancellationToken)
    {
        var renderer = CreateRenderer(writer);
        for (var index = 0; index < document.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var block = document[index];
            PrepareBlock(block, headingId, headings, UnknownLineBase);
            renderer.Render(block);
        }
    }

    /// <summary>Writes a chunk's HTML without preparing its blocks, which suits a caller that reads text out of it and takes the headings from <see cref="ReadHeadings"/>.</summary>
    internal void RenderBlocksOnly(MarkdownDocument document, TextWriter writer, CancellationToken cancellationToken)
    {
        var renderer = CreateRenderer(writer);
        for (var index = 0; index < document.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            renderer.Render(document[index]);
        }
    }

    /// <summary>Lists a chunk's headings in render order with empty ids, visiting blocks only because that is all a heading needs.</summary>
    internal static List<MarkdownHeading> ReadHeadings(MarkdownDocument document)
    {
        var headings = new List<MarkdownHeading>();
        var pending = new Stack<Block>();
        PushChildren(pending, document);
        while (pending.TryPop(out var block))
        {
            switch (block)
            {
                case HeadingBlock heading:
                    headings.Add(new MarkdownHeading(heading.Level, MarkdownInlineText.From(heading.Inline), string.Empty));
                    break;
                case ContainerBlock container:
                    PushChildren(pending, container);
                    break;
            }
        }

        return headings;
    }

    // Pushed last to first so blocks pop in document order.
    private static void PushChildren(Stack<Block> pending, ContainerBlock container)
    {
        for (var index = container.Count - 1; index >= 0; index--)
        {
            pending.Push(container[index]);
        }
    }

    private HtmlRenderer CreateRenderer(TextWriter writer)
    {
        var renderer = new HtmlRenderer(writer);
        pipeline.Setup(renderer);
        return renderer;
    }

    private IEnumerable<MarkdownSection> RenderChunk(
        MarkdownDocument document,
        MarkdownChunk chunk,
        int totalLength,
        int lineBase,
        Func<string, string> headingId,
        CancellationToken cancellationToken)
    {
        var writer = new StringWriter();
        var renderer = CreateRenderer(writer);

        var buffer = writer.GetStringBuilder();
        var headings = new List<MarkdownHeading>();
        var nesting = new MarkdownHtmlNesting();
        var blockCount = Math.Max(document.Count, 1);
        for (var index = 0; index < document.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var block = document[index];
            if (ShouldStartSection(buffer.Length, block, nesting.Depth))
            {
                yield return TakeSection(buffer, headings, ProgressAt(chunk, totalLength, index, blockCount));
                headings = [];
            }

            PrepareBlock(block, headingId, headings, lineBase);
            nesting.Track(block);
            renderer.Render(block);
        }

        if (buffer.Length > 0)
        {
            yield return TakeSection(buffer, headings, ProgressAt(chunk, totalLength, blockCount, blockCount));
        }
    }

    private static void PrepareBlock(Block block, Func<string, string> headingId, List<MarkdownHeading> headings, int lineBase)
    {
        PrepareNode(block, headingId, headings, lineBase);

        // Descendants() starts from a container, so a leaf block's inlines are reached through its Inline root.
        IEnumerable<MarkdownObject> descendants = block switch
        {
            ContainerBlock container => container.Descendants(),
            LeafBlock { Inline: { } inline } => inline.Descendants(),
            _ => [],
        };

        foreach (var node in descendants)
        {
            PrepareNode(node, headingId, headings, lineBase);
        }
    }

    private static void PrepareNode(MarkdownObject node, Func<string, string> headingId, List<MarkdownHeading> headings, int lineBase)
    {
        switch (node)
        {
            case HeadingBlock heading:
                var text = MarkdownInlineText.From(heading.Inline);
                var id = headingId(text);
                heading.GetAttributes().Id = id;
                var line = lineBase == UnknownLineBase ? MarkdownHeading.NoLine : lineBase + FirstLine(heading);
                headings.Add(new MarkdownHeading(heading.Level, text, id) { Line = line });
                break;
            case LinkInline { IsImage: true } image:
                image.GetAttributes().AddPropertyIfNotExist(LoadingAttribute, LazyLoading);
                break;
        }
    }

    // Markdig puts a setext heading on its underline; a title of several lines is placed on its last line, which is close enough to scroll to.
    private static int FirstLine(HeadingBlock heading) => heading.IsSetext ? heading.Line - 1 : heading.Line;

    private static MarkdownSection TakeSection(StringBuilder buffer, List<MarkdownHeading> headings, double progress)
    {
        var section = new MarkdownSection(buffer.ToString(), progress, headings);
        buffer.Clear();
        return section;
    }

    private static double ProgressAt(MarkdownChunk chunk, int totalLength, int blocksDone, int blockCount)
    {
        if (totalLength == 0)
        {
            return 1;
        }

        var offset = chunk.StartOffset + (double)(chunk.EndOffset - chunk.StartOffset) * blocksDone / blockCount;
        return Math.Min(offset / totalLength, 1);
    }

    // The page parses each section on its own, so a section ending inside an open details or div would have it closed early.
    private static bool ShouldStartSection(int length, Block next, int openHtmlContainers) =>
        openHtmlContainers > 0
            ? length >= OpenHtmlSectionLimit
            : length >= SectionHardLimit || (length >= SectionSoftLimit && next is HeadingBlock);
}
