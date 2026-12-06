namespace cMdViewer.Core.Rendering;

/// <summary>A heading of the rendered document, used to build the outline.</summary>
public sealed record MarkdownHeading(int Level, string Text, string Id)
{
    public const int NoLine = -1;

    /// <summary>Zero-based source line of the heading, or <see cref="NoLine"/> when the source was not scanned; it locates the heading and is not part of its identity.</summary>
    public int Line { get; init; } = NoLine;

    public bool Equals(MarkdownHeading? other) => other is not null && Level == other.Level && Text == other.Text && Id == other.Id;

    public override int GetHashCode() => HashCode.Combine(Level, Text, Id);
}
