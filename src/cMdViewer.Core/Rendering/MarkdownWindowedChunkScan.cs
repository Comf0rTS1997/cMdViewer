namespace cMdViewer.Core.Rendering;

/// <summary>Everything the pass takes from one chunk before its ids are known: headings without ids and the plain text.</summary>
internal sealed record MarkdownWindowedChunkScan(List<MarkdownHeading> Headings, MarkdownWindowedChunkText Text);
