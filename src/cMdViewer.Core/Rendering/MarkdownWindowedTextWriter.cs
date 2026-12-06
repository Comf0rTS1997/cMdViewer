using System.Buffers;
using System.Collections.Frozen;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace cMdViewer.Core.Rendering;

/// <summary>Receives a chunk's HTML as the renderer writes it and keeps only its plain text: tags dropped, entities decoded, whitespace collapsed to single spaces.</summary>
internal sealed class MarkdownWindowedTextWriter : TextWriter
{
    private const int InitialChars = 256 * 1024;
    private const int MaxTagNameChars = 16;
    private const int MaxEntityChars = 32;
    private const char Space = ' ';
    private const char ReplacementCharacter = (char)0xFFFD;
    private const int HexRadix = 16;
    private const int DecimalRadix = 10;
    private const int MaxCodePoint = 0x10FFFF;
    private const int SurrogateStart = 0xD800;
    private const int SurrogateEnd = 0xDFFF;
    private const int NoBreakSpace = 0xA0;
    private const string ScriptName = "script";
    private const string StyleName = "style";
    private const string RawEndPrefix = "</";

    // The ECMAScript \s set, so the page can normalise with a plain \s+ and agree with this class.
    private static readonly (int First, int Last)[] WhitespaceRanges =
    [
        (0x0009, 0x000D), (0x0020, 0x0020), (0x00A0, 0x00A0), (0x1680, 0x1680), (0x2000, 0x200A),
        (0x2028, 0x2029), (0x202F, 0x202F), (0x205F, 0x205F), (0x3000, 0x3000), (0xFEFF, 0xFEFF),
    ];

    private static readonly char[] WhitespaceCharacters = [.. WhitespaceRanges.SelectMany(range => Enumerable.Range(range.First, range.Last - range.First + 1)).Select(code => (char)code)];

    private static readonly SearchValues<char> Whitespace = SearchValues.Create(WhitespaceCharacters);

    private static readonly SearchValues<char> TextBreaks = SearchValues.Create([.. WhitespaceCharacters, '<', '&']);

    // Elements whose start or end separates the text before from the text after, in HTML reading terms.
    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> BlockTags = FrozenSet.ToFrozenSet(
        [
            "address", "article", "aside", "blockquote", "body", "br", "caption", "dd", "details", "dialog", "div", "dl", "dt", "fieldset", "figcaption", "figure",
            "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "li", "main", "nav", "ol", "p", "pre", "section",
            "summary", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul",
        ],
        StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();

    private readonly char[] tagName = new char[MaxTagNameChars];
    private readonly char[] entity = new char[MaxEntityChars];
    private char[] buffer = ArrayPool<char>.Shared.Rent(InitialChars);
    private State state;
    private int length;
    private bool pendingSpace;
    private bool closingTag;
    private int tagNameLength;
    private bool tagNameOverflow;
    private char quote;
    private int dashes;
    private string? rawName;
    private int rawMatched;
    private int entityLength;

    private enum State
    {
        Text,
        TagOpen,
        EndTagOpen,
        TagName,
        TagBody,
        TagQuoted,
        BangOpen,
        BangDash,
        Comment,
        Bogus,
        Raw,
        RawEnd,
        Entity,
    }

    public override Encoding Encoding => Encoding.Unicode;

    /// <summary>The plain text of everything written so far, without a trailing space; valid until the writer is disposed.</summary>
    public ReadOnlySpan<char> Text
    {
        get
        {
            Finish();
            return buffer.AsSpan(0, length);
        }
    }

    public static bool IsCollapsibleWhitespace(char character) => Whitespace.Contains(character);

    public override void Write(char value) => Append(new ReadOnlySpan<char>(in value));

    public override void Write(string? value) => Append(value);

    public override void Write(ReadOnlySpan<char> value) => Append(value);

    public override void Write(char[] buffer, int index, int count) => Append(buffer.AsSpan(index, count));

    protected override void Dispose(bool disposing)
    {
        if (disposing && buffer.Length > 0)
        {
            ArrayPool<char>.Shared.Return(buffer);
            buffer = [];
        }

        base.Dispose(disposing);
    }

    private void Append(ReadOnlySpan<char> html)
    {
        var position = 0;
        while (position < html.Length)
        {
            position += Consume(html[position..]);
        }
    }

    // Returns how many characters were used; zero means the state changed and the same character must be read again.
    private int Consume(ReadOnlySpan<char> span) => state switch
    {
        State.Text => ConsumeText(span),
        State.TagOpen => ConsumeTagOpen(span[0]),
        State.EndTagOpen => ConsumeEndTagOpen(span[0]),
        State.TagName => ConsumeTagName(span),
        State.TagBody => ConsumeTagBody(span),
        State.TagQuoted => ConsumeTagQuoted(span),
        State.BangOpen => ConsumeBangOpen(span[0]),
        State.BangDash => ConsumeBangDash(span[0]),
        State.Comment => ConsumeComment(span),
        State.Bogus => ConsumeBogus(span),
        State.Raw => ConsumeRaw(span),
        State.RawEnd => ConsumeRawEnd(span[0]),
        _ => ConsumeEntity(span[0]),
    };

    private int ConsumeText(ReadOnlySpan<char> span)
    {
        var run = span.IndexOfAny(TextBreaks);
        if (run != 0)
        {
            var plain = run < 0 ? span.Length : run;
            EmitText(span[..plain]);
            return plain;
        }

        switch (span[0])
        {
            case '<':
                state = State.TagOpen;
                return 1;
            case '&':
                state = State.Entity;
                entityLength = 0;
                return 1;
        }

        var spaces = 1;
        while (spaces < span.Length && IsCollapsibleWhitespace(span[spaces]))
        {
            spaces++;
        }

        pendingSpace = true;
        return spaces;
    }

    private int ConsumeTagOpen(char character)
    {
        if (char.IsAsciiLetter(character))
        {
            StartTagName(false);
            return 0;
        }

        switch (character)
        {
            case '/':
                state = State.EndTagOpen;
                return 1;
            case '!':
                state = State.BangOpen;
                return 1;
            case '?':
                state = State.Bogus;
                return 1;
        }

        // A lone less-than sign is text, as in "a < b".
        EmitText("<");
        state = State.Text;
        return 0;
    }

    private int ConsumeEndTagOpen(char character)
    {
        if (!char.IsAsciiLetter(character))
        {
            state = State.Bogus;
            return 0;
        }

        StartTagName(true);
        return 0;
    }

    private void StartTagName(bool closing)
    {
        closingTag = closing;
        tagNameLength = 0;
        tagNameOverflow = false;
        state = State.TagName;
    }

    private int ConsumeTagName(ReadOnlySpan<char> span)
    {
        var used = 0;
        while (used < span.Length && (char.IsAsciiLetterOrDigit(span[used]) || span[used] == '-'))
        {
            if (tagNameLength < MaxTagNameChars)
            {
                tagName[tagNameLength++] = span[used];
            }
            else
            {
                tagNameOverflow = true;
            }

            used++;
        }

        if (used < span.Length)
        {
            EndTagName();
        }

        return used;
    }

    private void EndTagName()
    {
        state = State.TagBody;
        rawName = null;
        if (tagNameOverflow)
        {
            return;
        }

        var name = tagName.AsSpan(0, tagNameLength);
        if (BlockTags.Contains(name))
        {
            pendingSpace = true;
        }
        else if (!closingTag)
        {
            rawName = RawTextName(name);
        }
    }

    private static string? RawTextName(ReadOnlySpan<char> name)
    {
        if (name.Equals(ScriptName, StringComparison.OrdinalIgnoreCase))
        {
            return ScriptName;
        }

        return name.Equals(StyleName, StringComparison.OrdinalIgnoreCase) ? StyleName : null;
    }

    private int ConsumeTagBody(ReadOnlySpan<char> span)
    {
        var index = span.IndexOfAny('>', '"', '\'');
        if (index < 0)
        {
            return span.Length;
        }

        if (span[index] != '>')
        {
            quote = span[index];
            state = State.TagQuoted;
            return index + 1;
        }

        state = rawName is null ? State.Text : State.Raw;
        rawMatched = 0;
        return index + 1;
    }

    private int ConsumeTagQuoted(ReadOnlySpan<char> span)
    {
        var index = span.IndexOf(quote);
        if (index < 0)
        {
            return span.Length;
        }

        state = State.TagBody;
        return index + 1;
    }

    private int ConsumeBangOpen(char character)
    {
        state = character == '-' ? State.BangDash : State.Bogus;
        return 1;
    }

    private int ConsumeBangDash(char character)
    {
        state = character == '-' ? State.Comment : State.Bogus;
        dashes = 0;
        return 1;
    }

    private int ConsumeComment(ReadOnlySpan<char> span)
    {
        for (var index = 0; index < span.Length; index++)
        {
            if (span[index] == '-')
            {
                dashes++;
            }
            else if (span[index] == '>' && dashes >= 2)
            {
                state = State.Text;
                return index + 1;
            }
            else
            {
                dashes = 0;
            }
        }

        return span.Length;
    }

    private int ConsumeBogus(ReadOnlySpan<char> span)
    {
        var index = span.IndexOf('>');
        if (index < 0)
        {
            return span.Length;
        }

        state = State.Text;
        return index + 1;
    }

    // Script and style content is code, not text, so it is skipped up to the matching end tag.
    private int ConsumeRaw(ReadOnlySpan<char> span)
    {
        var used = 0;
        while (used < span.Length)
        {
            var character = span[used];
            var expected = rawMatched < RawEndPrefix.Length ? RawEndPrefix[rawMatched] : rawName![rawMatched - RawEndPrefix.Length];
            if (char.ToLowerInvariant(character) == expected)
            {
                rawMatched++;
                used++;
                if (rawMatched == RawEndPrefix.Length + rawName!.Length)
                {
                    state = State.RawEnd;
                    return used;
                }

                continue;
            }

            // A mismatch restarts the match, and the character itself may start the next one.
            rawMatched = 0;
            if (character != '<')
            {
                used++;
            }
        }

        return used;
    }

    private int ConsumeRawEnd(char character)
    {
        // "</scripted" is not the end tag, so the content goes on.
        if (character is '>' or '/' || IsCollapsibleWhitespace(character))
        {
            state = State.TagBody;
            rawName = null;
            return 0;
        }

        state = State.Raw;
        rawMatched = 0;
        return 0;
    }

    private int ConsumeEntity(char character)
    {
        if (character == ';')
        {
            ResolveEntity();
            state = State.Text;
            return 1;
        }

        if (entityLength < MaxEntityChars && IsEntityCharacter(character))
        {
            entity[entityLength++] = character;
            return 1;
        }

        // Not an entity after all: the ampersand and what followed it are text.
        EmitLiteralEntity(false);
        state = State.Text;
        return 0;
    }

    private bool IsEntityCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || (character == '#' && entityLength == 0);

    private void ResolveEntity()
    {
        var name = entity.AsSpan(0, entityLength);
        if (name.Length > 1 && name[0] == '#')
        {
            EmitCodePoint(ParseNumericReference(name[1..]));
            return;
        }

        var decoded = DecodeNamed(name);
        if (decoded is null)
        {
            EmitLiteralEntity(true);
            return;
        }

        EmitDecoded(decoded);
    }

    private static string? DecodeNamed(ReadOnlySpan<char> name)
    {
        switch (name)
        {
            case "amp":
                return "&";
            case "lt":
                return "<";
            case "gt":
                return ">";
            case "quot":
                return "\"";
            case "apos":
                return "'";
            case "nbsp":
                return ((char)NoBreakSpace).ToString();
        }

        var reference = string.Concat("&", name, ";");
        var decoded = WebUtility.HtmlDecode(reference);
        return string.Equals(decoded, reference, StringComparison.Ordinal) ? null : decoded;
    }

    private static int ParseNumericReference(ReadOnlySpan<char> digits)
    {
        var hexadecimal = digits.Length > 1 && digits[0] is 'x' or 'X';
        var radix = hexadecimal ? HexRadix : DecimalRadix;
        var value = 0L;
        foreach (var digit in hexadecimal ? digits[1..] : digits)
        {
            var number = char.IsAsciiDigit(digit) ? digit - '0' : (char.IsAsciiHexDigit(digit) ? char.ToLowerInvariant(digit) - 'a' + DecimalRadix : radix);
            if (number >= radix)
            {
                return -1;
            }

            value = Math.Min((value * radix) + number, MaxCodePoint + 1L);
        }

        return (int)value;
    }

    private void EmitCodePoint(int codePoint)
    {
        if (codePoint < 0)
        {
            EmitLiteralEntity(true);
            return;
        }

        var valid = codePoint is > 0 and <= MaxCodePoint && codePoint is < SurrogateStart or > SurrogateEnd;
        EmitDecoded(valid ? char.ConvertFromUtf32(codePoint) : ReplacementCharacter.ToString());
    }

    private void EmitLiteralEntity(bool terminated)
    {
        EmitText("&");
        EmitText(entity.AsSpan(0, entityLength));
        if (terminated)
        {
            EmitText(";");
        }
    }

    private void EmitDecoded(string decoded)
    {
        foreach (var character in decoded)
        {
            if (IsCollapsibleWhitespace(character))
            {
                pendingSpace = true;
            }
            else
            {
                EmitText(new ReadOnlySpan<char>(in character));
            }
        }
    }

    private void EmitText(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return;
        }

        Reserve(text.Length + 1);
        if (pendingSpace && length > 0)
        {
            buffer[length++] = Space;
        }

        pendingSpace = false;
        text.CopyTo(buffer.AsSpan(length));
        length += text.Length;
    }

    private void Reserve(int extra)
    {
        if (length + extra <= buffer.Length)
        {
            return;
        }

        var bigger = ArrayPool<char>.Shared.Rent(Math.Max(buffer.Length * 2, length + extra));
        buffer.AsSpan(0, length).CopyTo(bigger);
        ArrayPool<char>.Shared.Return(buffer);
        buffer = bigger;
    }

    // Whatever the text ends in is final: an entity cut short is literal, and an unfinished tag is dropped.
    private void Finish()
    {
        if (state != State.Entity)
        {
            return;
        }

        EmitLiteralEntity(false);
        state = State.Text;
    }
}
