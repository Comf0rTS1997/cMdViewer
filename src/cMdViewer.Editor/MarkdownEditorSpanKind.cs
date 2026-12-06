namespace cMdViewer.Editor;

/// <summary>What a colored stretch of a Markdown source line is.</summary>
internal enum MarkdownEditorSpanKind
{
    Heading,
    Quote,
    ListMarker,
    Rule,
    Fence,
    FencedCode,
    CodeSpan,
    Emphasis,
    Strong,
    LinkText,
    LinkTarget,
    HtmlTag,
}
