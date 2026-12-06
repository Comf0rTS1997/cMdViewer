using cMdViewer.Core.Editing;
using cMdViewer.Editor;

namespace cMdViewer.Services;

/// <summary>The only place that names the editor assembly, so the CLR loads it when the first editor is created and not before.</summary>
public sealed class MarkdownEditorFactory : IMarkdownEditorFactory
{
    public IMarkdownEditor Create() => new MarkdownEditorHost();
}
