namespace cMdViewer.Core.Documents;

/// <summary>A frozen copy of a document's text that any thread may read, so an edit in progress never changes what is being rendered or saved.</summary>
public interface IDocumentText
{
    int Length { get; }

    string GetText();

    /// <summary>Writes the text in pieces, so saving a large document never needs one string of its whole size.</summary>
    void WriteTo(TextWriter writer);
}
