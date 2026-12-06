namespace cMdViewer.Core.Rendering;

/// <summary>How far the background index pass has come, in chunks.</summary>
public sealed record MarkdownWindowedProgress(int DoneChunks, int TotalChunks)
{
    public double Fraction => TotalChunks == 0 ? 1 : (double)DoneChunks / TotalChunks;
}
