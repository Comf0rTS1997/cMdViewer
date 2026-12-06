namespace cMdViewer.Core.Documents;

/// <summary>Reads document files and detects their text encoding.</summary>
public interface IDocumentReader
{
    Task<DocumentSource> ReadAsync(string path, CancellationToken cancellationToken);
}
