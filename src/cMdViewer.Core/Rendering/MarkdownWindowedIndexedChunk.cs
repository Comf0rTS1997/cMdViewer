namespace cMdViewer.Core.Rendering;

/// <summary>The headings of one chunk the index pass published, with ids that are unique across the whole document.</summary>
public sealed record MarkdownWindowedIndexedChunk(int ChunkIndex, IReadOnlyList<MarkdownHeading> Headings);
