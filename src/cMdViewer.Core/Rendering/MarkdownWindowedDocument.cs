using Markdig.Syntax;

namespace cMdViewer.Core.Rendering;

/// <summary>A very large document indexed so any chunk renders on demand, from any thread, to exactly the HTML and heading ids a full render gives it.</summary>
public sealed class MarkdownWindowedDocument
{
    // One core stays free so the pass and the search never starve the rest of the machine.
    private const int ReservedProcessors = 1;
    private const int MinWorkers = 1;

    // Every extra index worker makes each garbage collection copy more live parse trees, and two measured fastest.
    private const int MaxIndexWorkers = 2;

    private static readonly IProgress<MarkdownWindowedProgress> NoProgress = new Progress<MarkdownWindowedProgress>();

    private readonly string text;
    private readonly MarkdownDocumentRenderer renderer;
    private readonly List<MarkdownDefinition> definitions;

    // One more entry than there are chunks: the end of the text, so chunk i spans [chunkStarts[i], chunkStarts[i + 1]).
    private readonly int[] chunkStarts;
    private readonly int[] chunkChars;
    private readonly MarkdownWindowedIndexStore headings;
    private readonly MarkdownWindowedSearchSlot searches = new();

    private MarkdownWindowedDocument(string text, MarkdownDocumentRenderer renderer, List<MarkdownDefinition> definitions, int[] chunkStarts)
    {
        this.text = text;
        this.renderer = renderer;
        this.definitions = definitions;
        this.chunkStarts = chunkStarts;
        chunkChars = Enumerable.Range(0, ChunkCount).Select(index => chunkStarts[index + 1] - chunkStarts[index]).ToArray();
        headings = new MarkdownWindowedIndexStore(ChunkCount);
    }

    public int TextLength => text.Length;

    public int ChunkCount => chunkStarts.Length - 1;

    /// <summary>Source characters of every chunk in order, without the shared definitions a chunk is parsed with.</summary>
    public IReadOnlyList<int> ChunkCharCounts => chunkChars;

    /// <summary>How many chunks, counted from the first, have their heading ids and so render without waiting.</summary>
    public int PublishedChunkCount => headings.PublishedCount;

    public int ChunkStartOffset(int index)
    {
        ValidateIndex(index);
        return chunkStarts[index];
    }

    public int ChunkChars(int index)
    {
        ValidateIndex(index);
        return chunkChars[index];
    }

    /// <summary>Renders chunk 0 at once: its ids only depend on its own headings, so it never waits for the index pass.</summary>
    public MarkdownWindowedChunk RenderFirstChunk(CancellationToken cancellationToken) =>
        Render(0, new HeadingSlugger().Create, cancellationToken);

    /// <summary>Renders one chunk with the ids the index pass recorded, so the order chunks are requested in never changes an id.</summary>
    public async ValueTask<MarkdownWindowedChunk> RenderChunkAsync(int index, CancellationToken cancellationToken)
    {
        ValidateIndex(index);
        if (index == 0)
        {
            return RenderFirstChunk(cancellationToken);
        }

        // A chunk's ids depend on every heading before it, so it waits for the pass, and fails rather than waits forever when no pass can reach it.
        var ids = await headings.WaitForIdsAsync(index, cancellationToken).ConfigureAwait(false);
        var replay = new MarkdownWindowedHeadingReplay(index, ids);
        var chunk = Render(index, replay.Next, cancellationToken);
        replay.EnsureAllUsed();
        return chunk;
    }

    /// <summary>Starts the background index pass at once, once per document; disposing it stops it and keeps what it published.</summary>
    public MarkdownWindowedIndexPass StartIndexPass(CancellationToken cancellationToken) => StartIndexPass(NoProgress, cancellationToken);

    /// <summary>Like <see cref="StartIndexPass(CancellationToken)"/>, and reports every chunk as it is done, so the progress must not block.</summary>
    public MarkdownWindowedIndexPass StartIndexPass(IProgress<MarkdownWindowedProgress> progress, CancellationToken cancellationToken) =>
        StartIndexPass(Math.Clamp(Environment.ProcessorCount - ReservedProcessors, MinWorkers, MaxIndexWorkers), progress, cancellationToken);

    internal MarkdownWindowedIndexPass StartIndexPass(int parallelism, CancellationToken cancellationToken) => StartIndexPass(parallelism, NoProgress, cancellationToken);

    internal MarkdownWindowedIndexPass StartIndexPass(int parallelism, IProgress<MarkdownWindowedProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, MinWorkers);
        return new MarkdownWindowedIndexPass(this, headings, progress, parallelism, cancellationToken);
    }

    /// <summary>Counts the term in the text of the whole document, waiting cancellably for the index pass to finish; a newer search cancels this one.</summary>
    public async Task<MarkdownWindowedSearchResult> SearchAsync(string term, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(term);
        var normalized = MarkdownWindowedSearch.NormalizeTerm(term);
        using var search = searches.Begin(cancellationToken);
        await headings.WaitForCompletionAsync(search.Token).ConfigureAwait(false);
        var workers = Math.Max(MinWorkers, Environment.ProcessorCount - ReservedProcessors);
        var counts = await Task.Run(() => MarkdownWindowedSearch.CountPerChunk(headings.Texts, normalized, workers, search.Token), search.Token).ConfigureAwait(false);
        return new MarkdownWindowedSearchResult(normalized, counts);
    }

    /// <summary>Finds the chunk holding a heading id; only ids of chunks the pass has published are known.</summary>
    public bool TryFindChunk(string headingId, out int chunkIndex) => headings.TryFindChunk(headingId, out chunkIndex);

    internal static MarkdownWindowedDocument Open(string text, MarkdownDocumentRenderer renderer, int targetChunkChars, int hardChunkChars, CancellationToken cancellationToken)
    {
        var definitions = MarkdownDefinitionCollector.Collect(text);
        var starts = new List<int>();
        foreach (var range in MarkdownChunker.SplitRanges(text, targetChunkChars, hardChunkChars))
        {
            cancellationToken.ThrowIfCancellationRequested();
            starts.Add(range.Start);
        }

        starts.Add(text.Length);
        return new MarkdownWindowedDocument(text, renderer, definitions, starts.ToArray());
    }

    /// <summary>Parses and renders a chunk only to take its headings and plain text, so neither the tree nor the markup outlives the call.</summary>
    internal MarkdownWindowedChunkScan Scan(int index, CancellationToken cancellationToken)
    {
        var document = Parse(index);
        using var writer = new MarkdownWindowedTextWriter();
        renderer.RenderBlocksOnly(document, writer, cancellationToken);
        return new MarkdownWindowedChunkScan(MarkdownDocumentRenderer.ReadHeadings(document), MarkdownWindowedChunkText.Create(writer.Text));
    }

    private MarkdownWindowedChunk Render(int index, Func<string, string> headingId, CancellationToken cancellationToken)
    {
        var chunkHeadings = new List<MarkdownHeading>();
        var html = renderer.RenderChunkHtml(Parse(index), headingId, chunkHeadings, cancellationToken);
        return new MarkdownWindowedChunk(index, html, chunkHeadings);
    }

    private MarkdownDocument Parse(int index)
    {
        var chunk = MarkdownChunker.CreateChunk(text, chunkStarts[index], chunkStarts[index + 1], definitions);
        return renderer.ParseChunk(chunk, index);
    }

    private void ValidateIndex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ChunkCount);
    }
}
