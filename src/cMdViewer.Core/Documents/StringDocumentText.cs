namespace cMdViewer.Core.Documents;

/// <summary>A document text that is already a string.</summary>
public sealed class StringDocumentText : IDocumentText
{
    private readonly string text;

    public StringDocumentText(string text)
    {
        this.text = text;
    }

    public int Length => text.Length;

    public string GetText() => text;

    public void WriteTo(TextWriter writer) => writer.Write(text);
}
