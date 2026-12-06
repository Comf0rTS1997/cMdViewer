namespace cMdViewer.Core.Rendering;

/// <summary>One insertable slice of the document with the headings it contains; <see cref="Progress"/> runs from 0 to 1.</summary>
public sealed record MarkdownSection(string Html, double Progress, IReadOnlyList<MarkdownHeading> Headings);
