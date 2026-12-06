namespace cMdViewer.Core.Documents;

/// <summary>Raised when a file exceeds the size the viewer can render safely.</summary>
public sealed class DocumentTooLargeException(string message) : IOException(message);
