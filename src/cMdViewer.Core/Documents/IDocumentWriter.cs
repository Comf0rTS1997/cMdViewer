using System.Text;

namespace cMdViewer.Core.Documents;

/// <summary>Saves document text back to its file.</summary>
public interface IDocumentWriter
{
    Task<DocumentSaveResult> WriteAsync(string path, IDocumentText text, Encoding encoding, CancellationToken cancellationToken);
}
