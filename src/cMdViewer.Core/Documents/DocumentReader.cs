using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace cMdViewer.Core.Documents;

/// <summary>Reads document files while editors hold them open, detecting BOMs and falling back to a legacy code page.</summary>
public sealed class DocumentReader : IDocumentReader
{
    private const double BytesPerMegabyte = 1024 * 1024;
    private const double TenthsPerUnit = 10;
    private const string MegabyteFormat = "0.#";

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf32LeBom = [0xFF, 0xFE, 0x00, 0x00];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];

    private readonly Encoding fallbackEncoding;
    private readonly Encoding strictFallbackEncoding;
    private readonly long maxSizeInBytes;

    public DocumentReader(Encoding fallbackEncoding, long maxSizeInBytes)
    {
        this.fallbackEncoding = fallbackEncoding;
        strictFallbackEncoding = DocumentEncodings.Strict(fallbackEncoding);
        this.maxSizeInBytes = maxSizeInBytes;
    }

    public async Task<DocumentSource> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var bytes = await ReadBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);

        // Decoding a large file takes long enough to stall the caller, which is usually the UI thread.
        var (text, encoding, isLossless) = await Task.Run(() => Decode(bytes.Span), cancellationToken).ConfigureAwait(false);
        return new DocumentSource(fullPath, text, DocumentEncodings.NameOf(encoding), bytes.Length, encoding) { CanSaveBack = isLossless };
    }

    private async Task<ReadOnlyMemory<byte>> ReadBytesAsync(string fullPath, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };

        var stream = new FileStream(fullPath, options);
        await using (stream.ConfigureAwait(false))
        {
            return await ReadToEndAsync(fullPath, stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads to the end of the stream, which an editor may have made shorter or longer than its length said.</summary>
    internal async Task<ReadOnlyMemory<byte>> ReadToEndAsync(string fullPath, Stream stream, CancellationToken cancellationToken)
    {
        var expectedLength = stream.Length;
        EnsureWithinLimit(fullPath, expectedLength);

        // One read into a buffer of the expected size is about twice as fast on large files as copying through small reads.
        var bytes = GC.AllocateUninitializedArray<byte>((int)expectedLength);
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
        if (length < bytes.Length)
        {
            return bytes.AsMemory(0, length);
        }

        if (stream.Length == length)
        {
            return bytes;
        }

        // The file grew after its length was read, so the rest is read on to its end.
        using var rest = new MemoryStream();
        await stream.CopyToAsync(rest, cancellationToken).ConfigureAwait(false);
        return rest.Length == 0 ? bytes : Append(fullPath, bytes, rest);
    }

    private ReadOnlyMemory<byte> Append(string fullPath, byte[] bytes, MemoryStream rest)
    {
        EnsureWithinLimit(fullPath, bytes.LongLength + rest.Length);
        var combined = GC.AllocateUninitializedArray<byte>(bytes.Length + (int)rest.Length);
        bytes.CopyTo(combined, 0);
        rest.GetBuffer().AsSpan(0, (int)rest.Length).CopyTo(combined.AsSpan(bytes.Length));
        return combined;
    }

    private void EnsureWithinLimit(string path, long length)
    {
        if (length <= maxSizeInBytes)
        {
            return;
        }

        throw new DocumentTooLargeException(
            $"\"{Path.GetFileName(path)}\" is {Megabytes(Math.Ceiling(Tenths(length)))} MB. Files up to {Megabytes(Math.Floor(Tenths(maxSizeInBytes)))} MB are supported.");
    }

    // The size rounds up and the limit down, so a file just over the limit never reads as the limit itself.
    private static double Tenths(long bytes) => bytes * TenthsPerUnit / BytesPerMegabyte;

    private static string Megabytes(double tenths) => (tenths / TenthsPerUnit).ToString(MegabyteFormat, CultureInfo.CurrentCulture);

    private (string Text, Encoding Encoding, bool IsLossless) Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Utf8Bom))
        {
            return DecodeMarked(bytes[Utf8Bom.Length..], DocumentEncodings.Utf8Bom);
        }

        // UTF-32 LE must be checked before UTF-16 LE because its BOM starts with the same two bytes.
        if (bytes.StartsWith(Utf32LeBom))
        {
            return DecodeMarked(bytes[Utf32LeBom.Length..], DocumentEncodings.Utf32Le);
        }

        if (bytes.StartsWith(Utf16LeBom))
        {
            return DecodeMarked(bytes[Utf16LeBom.Length..], DocumentEncodings.Utf16Le);
        }

        if (bytes.StartsWith(Utf16BeBom))
        {
            return DecodeMarked(bytes[Utf16BeBom.Length..], DocumentEncodings.Utf16Be);
        }

        if (Utf8.IsValid(bytes))
        {
            return (Encoding.UTF8.GetString(bytes), DocumentEncodings.Utf8, true);
        }

        return (fallbackEncoding.GetString(bytes), strictFallbackEncoding, true);
    }

    // The encodings are strict, so a byte that does not belong shows up here instead of silently turning into a replacement character.
    private static (string Text, Encoding Encoding, bool IsLossless) DecodeMarked(ReadOnlySpan<byte> payload, Encoding strict)
    {
        try
        {
            return (strict.GetString(payload), strict, true);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.GetEncoding(strict.CodePage).GetString(payload), strict, false);
        }
    }
}
