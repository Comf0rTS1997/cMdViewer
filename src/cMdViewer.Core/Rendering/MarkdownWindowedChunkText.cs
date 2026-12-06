using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace cMdViewer.Core.Rendering;

/// <summary>The searchable text of one chunk, held as UTF-8 when that is smaller than UTF-16, so the index stays near one byte per character of text.</summary>
internal readonly struct MarkdownWindowedChunkText
{
    private readonly byte[] bytes;
    private readonly bool isUtf8;

    private MarkdownWindowedChunkText(byte[] bytes, bool isUtf8, int charCount)
    {
        this.bytes = bytes;
        this.isUtf8 = isUtf8;
        CharCount = charCount;
    }

    /// <summary>Bytes the text occupies in the index.</summary>
    public int StoredBytes => bytes.Length;

    /// <summary>Length of the text in UTF-16 code units, which is the size of buffer <see cref="Read"/> needs.</summary>
    public int CharCount { get; }

    public static MarkdownWindowedChunkText Create(ReadOnlySpan<char> text)
    {
        var utf8 = EncodeUtf8(text);
        return utf8 is null
            ? new MarkdownWindowedChunkText(MemoryMarshal.AsBytes(text).ToArray(), false, text.Length)
            : new MarkdownWindowedChunkText(utf8, true, text.Length);
    }

    /// <summary>Returns the text, decoded into <paramref name="scratch"/> when it is stored as UTF-8; the span is valid until the scratch is reused.</summary>
    public ReadOnlySpan<char> Read(Span<char> scratch)
    {
        if (!isUtf8)
        {
            return MemoryMarshal.Cast<byte, char>(bytes);
        }

        var written = Encoding.UTF8.GetChars(bytes, scratch);
        return scratch[..written];
    }

    // Text with an unpaired surrogate cannot make the round trip, so it is kept as UTF-16.
    private static byte[]? EncodeUtf8(ReadOnlySpan<char> text)
    {
        var count = Encoding.UTF8.GetByteCount(text);
        if (count >= text.Length * sizeof(char))
        {
            return null;
        }

        var encoded = new byte[count];
        var status = Utf8.FromUtf16(text, encoded, out _, out var written, false, true);
        return status == OperationStatus.Done && written == count ? encoded : null;
    }
}
