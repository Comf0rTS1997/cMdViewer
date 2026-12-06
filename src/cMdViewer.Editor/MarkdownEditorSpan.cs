namespace cMdViewer.Editor;

/// <summary>A stretch of a line, as a start and length within the line.</summary>
internal readonly record struct MarkdownEditorSpan(int Start, int Length, MarkdownEditorSpanKind Kind);
