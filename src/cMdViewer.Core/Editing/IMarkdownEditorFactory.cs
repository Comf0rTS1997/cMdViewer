namespace cMdViewer.Core.Editing;

/// <summary>Creates editors on demand, so nothing of the editor is loaded until a document is edited.</summary>
public interface IMarkdownEditorFactory
{
    IMarkdownEditor Create();
}
