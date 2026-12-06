namespace cMdViewer.Editor;

/// <summary>The fenced code block a line is in: the character and length of the fence that opened it, or none.</summary>
internal readonly record struct MarkdownEditorFence(char Marker, int Length)
{
    public static MarkdownEditorFence None => default;

    public bool IsOpen => Length > 0;
}
