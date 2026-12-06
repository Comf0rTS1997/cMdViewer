namespace cMdViewer.Services;

/// <summary>What the page needs to lay out a windowed document before any chunk arrives; the anchor says where it opens, null for the top.</summary>
public sealed record WindowedDocumentLayout(IReadOnlyList<int> ChunkChars, int BudgetChars, int? AnchorChunk, string? AnchorId);
