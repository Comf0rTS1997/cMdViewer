using System.Text;

namespace cMdViewer.Core.Documents;

/// <summary>Decoded contents of a document file, with the encoding to save it back in.</summary>
public sealed record DocumentSource(string Path, string Text, string EncodingName, long SizeInBytes, Encoding Encoding)
{
    /// <summary>For a document that is not saved back, so its encoding is never used.</summary>
    public DocumentSource(string path, string text, string encodingName, long sizeInBytes)
        : this(path, text, encodingName, sizeInBytes, DocumentEncodings.Utf8)
    {
    }

    /// <summary>False when the file held bytes that are not valid in its encoding, which show as replacement characters and would be written back as other bytes.</summary>
    public bool CanSaveBack { get; init; } = true;
}
