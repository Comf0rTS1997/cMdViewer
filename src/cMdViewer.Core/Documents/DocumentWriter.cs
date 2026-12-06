using System.Text;

namespace cMdViewer.Core.Documents;

/// <summary>Replaces a document file in one step, so a crash or a full disk never leaves it half-written.</summary>
public sealed class DocumentWriter : IDocumentWriter
{
    private const int BufferSize = 64 * 1024;
    private const string TemporaryExtension = ".tmp";

    // Encoding and writing are CPU and disk work in pieces, so one worker thread does all of it instead of the caller's.
    public Task<DocumentSaveResult> WriteAsync(string path, IDocumentText text, Encoding encoding, CancellationToken cancellationToken) =>
        Task.Run(() => Write(Path.GetFullPath(path), text, encoding, cancellationToken), cancellationToken);

    private static DocumentSaveResult Write(string fullPath, IDocumentText text, Encoding encoding, CancellationToken cancellationToken)
    {
        // The link itself would be replaced by a plain file, so the file it points to is written.
        var target = File.Exists(fullPath) ? File.ResolveLinkTarget(fullPath, true)?.FullName ?? fullPath : fullPath;
        try
        {
            return Replace(target, text, encoding, cancellationToken);
        }
        catch (EncoderFallbackException)
        {
            // A legacy code page that cannot hold what was typed; UTF-8 holds everything and any reader detects it.
            return ReplaceAsUtf8(target, text, cancellationToken);
        }
    }

    private static DocumentSaveResult ReplaceAsUtf8(string fullPath, IDocumentText text, CancellationToken cancellationToken)
    {
        try
        {
            return Replace(fullPath, text, DocumentEncodings.Utf8, cancellationToken);
        }
        catch (EncoderFallbackException exception)
        {
            // Text with a lone surrogate half cannot be written in any encoding, and a save reports that like any other save that did not happen.
            throw new IOException("The text contains a character that cannot be written to a file.", exception);
        }
    }

    private static DocumentSaveResult Replace(string fullPath, IDocumentText text, Encoding encoding, CancellationToken cancellationToken)
    {
        var temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}{TemporaryExtension}");
        try
        {
            var size = WriteTemporary(temporaryPath, text, encoding, cancellationToken);
            Commit(temporaryPath, fullPath);
            return new DocumentSaveResult(encoding, DocumentEncodings.NameOf(encoding), size);
        }
        catch
        {
            // When the replacement failed halfway the original may be gone, and then the temporary file is the only copy left.
            if (File.Exists(fullPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }
    }

    // Replacing keeps the file's attributes and permissions; a file deleted since it was opened is simply written again.
    private static void Commit(string temporaryPath, string fullPath)
    {
        if (File.Exists(fullPath))
        {
            File.Replace(temporaryPath, fullPath, null);
            return;
        }

        File.Move(temporaryPath, fullPath);
    }

    private static long WriteTemporary(string temporaryPath, IDocumentText text, Encoding encoding, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan);
        using (var writer = new StreamWriter(stream, encoding, BufferSize, leaveOpen: true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            text.WriteTo(writer);
        }

        return stream.Length;
    }
}
