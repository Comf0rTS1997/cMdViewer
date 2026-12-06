namespace cMdViewer.Services;

/// <summary>What the Save dialog starts with: the file name and the file types it offers, as a dialog filter.</summary>
public sealed record ImageSavePlan(string FileName, string Filter);
