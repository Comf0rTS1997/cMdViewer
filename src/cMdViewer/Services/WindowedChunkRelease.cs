namespace cMdViewer.Services;

/// <summary>The page dropped these chunks from its window, so the host may forget anything it cached for them.</summary>
public sealed record ChunkRelease(int Generation, IReadOnlyList<int> Indexes);
