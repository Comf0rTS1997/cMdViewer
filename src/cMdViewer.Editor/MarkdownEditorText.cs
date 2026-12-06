using System.IO;
using cMdViewer.Core.Documents;
using ICSharpCode.AvalonEdit.Document;

namespace cMdViewer.Editor;

/// <summary>A snapshot of the editor's text; taking it shares the editor's storage, and only an edit afterwards copies the part it changes.</summary>
internal sealed class MarkdownEditorText : IDocumentText
{
    private readonly ITextSource snapshot;

    public MarkdownEditorText(ITextSource snapshot)
    {
        this.snapshot = snapshot;
    }

    public int Length => snapshot.TextLength;

    public string GetText() => snapshot.Text;

    public void WriteTo(TextWriter writer) => snapshot.WriteTextTo(writer);
}
