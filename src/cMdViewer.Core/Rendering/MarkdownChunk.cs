namespace cMdViewer.Core.Rendering;

/// <summary>A slice of the source that can be parsed on its own; offsets locate it in the full text.</summary>
internal readonly record struct MarkdownChunk(string Text, int StartOffset, int EndOffset)
{
    /// <summary>Lines of definitions that come before the chunk's own text, which are not lines of the document.</summary>
    public int LeadingLines { get; init; }
}

/// <summary>Where a chunk lies in the full text, without a copy of it.</summary>
internal readonly record struct MarkdownChunkRange(int Start, int End);
