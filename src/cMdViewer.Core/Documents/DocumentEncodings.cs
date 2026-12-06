using System.Text;

namespace cMdViewer.Core.Documents;

/// <summary>The text encodings a document can be read in and saved back in, strict so a save never silently replaces a character.</summary>
public static class DocumentEncodings
{
    public const string Utf8Name = "UTF-8";
    public const string Utf8BomName = "UTF-8 with BOM";
    public const string Utf16LeName = "UTF-16 LE";
    public const string Utf16BeName = "UTF-16 BE";
    public const string Utf32LeName = "UTF-32 LE";

    private const int Utf16LeCodePage = 1200;
    private const int Utf16BeCodePage = 1201;
    private const int Utf32LeCodePage = 12000;
    private const int Utf8CodePage = 65001;

    public static Encoding Utf8 { get; } = new UTF8Encoding(false, true);

    public static Encoding Utf8Bom { get; } = new UTF8Encoding(true, true);

    public static Encoding Utf16Le { get; } = new UnicodeEncoding(false, true, true);

    public static Encoding Utf16Be { get; } = new UnicodeEncoding(true, true, true);

    public static Encoding Utf32Le { get; } = new UTF32Encoding(false, true, true);

    /// <summary>The same code page, but throwing on a character it cannot hold where the original would write a question mark.</summary>
    public static Encoding Strict(Encoding encoding)
    {
        // A copy of the encoding itself, so it works for one taken straight from a provider that is not registered.
        var strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        return strict;
    }

    public static string NameOf(Encoding encoding) => encoding.CodePage switch
    {
        Utf8CodePage => encoding.GetPreamble().Length > 0 ? Utf8BomName : Utf8Name,
        Utf16LeCodePage => Utf16LeName,
        Utf16BeCodePage => Utf16BeName,
        Utf32LeCodePage => Utf32LeName,
        _ => encoding.WebName,
    };
}
