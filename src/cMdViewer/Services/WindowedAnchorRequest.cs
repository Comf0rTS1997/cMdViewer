namespace cMdViewer.Services;

/// <summary>A link in the page points at an id that is in none of the loaded chunks, so the host has to find the chunk that holds it.</summary>
public sealed record AnchorRequest(int Generation, string Id);
