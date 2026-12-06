namespace cMdViewer.Services;

/// <summary>Match count and the 1-based position of the active match; ActiveIndex is 0 when none is active.</summary>
public readonly record struct FindState(int Count, int ActiveIndex);
