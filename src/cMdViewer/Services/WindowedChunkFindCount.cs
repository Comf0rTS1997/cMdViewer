namespace cMdViewer.Services;

/// <summary>How many matches of the term the page found in the DOM of a loaded chunk; Term is the one the host sent, so a late count of an older find can be told apart.</summary>
public sealed record ChunkFindCount(int Generation, int Chunk, string Term, int Count);
