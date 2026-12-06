namespace cMdViewer.Core.Rendering;

/// <summary>The HTML of one chunk of a windowed document with the headings it contains, as the full render would produce them.</summary>
public sealed record MarkdownWindowedChunk(int ChunkIndex, string Html, IReadOnlyList<MarkdownHeading> Headings);
