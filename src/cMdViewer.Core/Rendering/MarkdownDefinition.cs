namespace cMdViewer.Core.Rendering;

/// <summary>A link reference, footnote, or abbreviation definition that other chunks may refer to; <see cref="FootnoteLabel"/> is set for footnotes only.</summary>
internal readonly record struct MarkdownDefinition(string Text, int Offset, string? FootnoteLabel);
