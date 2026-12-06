namespace cMdViewer.Services;

/// <summary>The page wants these chunks, most important first; the generation tells which load asked.</summary>
public sealed record ChunkRequest(int Generation, IReadOnlyList<int> Indexes);
