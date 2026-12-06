using System.Globalization;

namespace cMdViewer.Core.Rendering;

/// <summary>Context-free tests on a single Markdown line, as Markdig reads them.</summary>
internal static class MarkdownLineSyntax
{
    public const int MaxBlockIndent = 3;
    public const int MinFenceLength = 3;
    public const char ContainerFenceCharacter = ':';
    public const string FootnotePrefix = "[^";

    private const int TabStop = 4;
    private const int MathFenceLength = 2;
    private const int MaxAtxHeadingLevel = 6;
    private const int MaxOrderedMarkerDigits = 9;
    private const int MinThematicBreakLength = 3;
    private const int DefinitionContentColumn = 4;
    private const char MathFenceCharacter = '$';
    private const char Backtick = '`';
    private const char Tilde = '~';
    private const char DefinitionMarker = ':';
    private const string FrontMatterFence = "---";
    private const string FrontMatterEnd = "...";
    private const int MinDefinitionLength = 4;
    private const string AbbreviationPrefix = "*[";
    private const string DefinitionSeparator = "]:";
    private const int MinTitleLength = 2;

    public static bool IsAtxHeading(ReadOnlySpan<char> content)
    {
        var level = RunLength(content, '#');
        return level is > 0 and <= MaxAtxHeadingLevel && (level == content.Length || content[level] is ' ' or '\t');
    }

    public static bool IsThematicBreak(ReadOnlySpan<char> content) =>
        content[0] is '-' or '*' or '_'
        && content.Count(content[0]) >= MinThematicBreakLength
        && content.Trim([content[0], ' ', '\t']).IsEmpty;

    public static bool IsSetextUnderline(ReadOnlySpan<char> content) =>
        content[0] is '-' or '=' && content.TrimEnd().Trim(content[0]).IsEmpty;

    /// <summary>Markdig opens a definition item where the text after the colon starts at column four or later.</summary>
    public static bool IsDefinitionMarker(int indent, ReadOnlySpan<char> content) =>
        content[0] == DefinitionMarker && indent + 1 + Indentation(content[1..], out _) >= DefinitionContentColumn;

    /// <summary>Recognises a code or math fence opener and returns the fence character and length a closing fence must match.</summary>
    public static bool IsFenceOpener(ReadOnlySpan<char> content, out char character, out int length)
    {
        if (content.TrimEnd().SequenceEqual([MathFenceCharacter, MathFenceCharacter]))
        {
            character = MathFenceCharacter;
            length = MathFenceLength;
            return true;
        }

        character = content.IsEmpty ? default : content[0];
        length = character is Backtick or Tilde ? RunLength(content, character) : 0;

        // A backtick in the info string means the line is inline code, not a fence.
        return length >= MinFenceLength && !(character == Backtick && content[length..].Contains(Backtick));
    }

    public static bool IsFenceClose(ReadOnlySpan<char> content, char character, int openingLength)
    {
        var length = RunLength(content, character);
        return length >= openingLength && content[length..].IsWhiteSpace();
    }

    /// <summary>Returns the width of a bullet or ordered list marker, or 0; <paramref name="number"/> is the ordered item's number, or -1 for a bullet.</summary>
    public static int ListMarkerWidth(ReadOnlySpan<char> content, out int number)
    {
        number = -1;
        if (content[0] is '-' or '+' or '*')
        {
            return 1;
        }

        if (!char.IsAsciiDigit(content[0]))
        {
            return 0;
        }

        var digits = content.IndexOfAnyExceptInRange('0', '9');
        if (digits is <= 0 or > MaxOrderedMarkerDigits || content[digits] is not ('.' or ')'))
        {
            return 0;
        }

        number = int.Parse(content[..digits], CultureInfo.InvariantCulture);
        return digits + 1;
    }

    /// <summary>Recognises a single-line link reference, footnote, or abbreviation definition; <paramref name="separator"/> is where its label ends.</summary>
    public static bool IsDefinition(ReadOnlySpan<char> line, out int separator)
    {
        separator = -1;
        if (line.Length < MinDefinitionLength || (line[0] != '[' && line[0] != '*'))
        {
            return false;
        }

        if (line[0] == '*' && !line.StartsWith(AbbreviationPrefix))
        {
            return false;
        }

        separator = line.IndexOf(DefinitionSeparator, StringComparison.Ordinal);
        if (separator < 0)
        {
            return false;
        }

        // A footnote body spanning several lines is not copied, so only single-line footnotes can be shared.
        return line.StartsWith(FootnotePrefix) || line[0] == '*' || IsDestinationAndTitle(line[(separator + DefinitionSeparator.Length)..].Trim());
    }

    /// <summary>A link definition is a destination and at most a quoted title; anything else makes the line plain text.</summary>
    private static bool IsDestinationAndTitle(ReadOnlySpan<char> rest)
    {
        if (rest.IsEmpty)
        {
            return false;
        }

        var destinationEnd = rest[0] == '<' ? rest.IndexOf('>') + 1 : rest.IndexOfAny(' ', '\t');
        if (destinationEnd <= 0)
        {
            return destinationEnd < 0 && rest[0] != '<';
        }

        var title = rest[destinationEnd..].Trim();
        return title.IsEmpty
            || (title.Length >= MinTitleLength && ((title[0] == '"' && title[^1] == '"') || (title[0] == '\'' && title[^1] == '\'') || (title[0] == '(' && title[^1] == ')')));
    }

    public static bool IsAbbreviationDefinition(ReadOnlySpan<char> line) => line.StartsWith(AbbreviationPrefix) && IsDefinition(line, out _);

    public static bool IsLinkReferenceDefinition(ReadOnlySpan<char> line) =>
        line.Length > 0 && line[0] == '[' && !line.StartsWith(FootnotePrefix) && IsDefinition(line, out _);

    /// <summary>Front matter needs <c>---</c> on the first line and a closing line; without one Markdig reads a thematic break.</summary>
    public static bool HasFrontMatter(string text)
    {
        var firstLineEnd = text.AsSpan().IndexOfAny('\r', '\n');
        if (firstLineEnd < 0 || !IsFrontMatterFence(text.AsSpan(0, firstLineEnd)))
        {
            return false;
        }

        foreach (var line in text.AsSpan(firstLineEnd + 1).EnumerateLines())
        {
            if (IsFrontMatterEnd(line))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsFrontMatterFence(ReadOnlySpan<char> line) => line.TrimEnd().SequenceEqual(FrontMatterFence);

    public static bool IsFrontMatterEnd(ReadOnlySpan<char> line) =>
        IsFrontMatterFence(line) || line.TrimEnd().SequenceEqual(FrontMatterEnd);

    /// <summary>Returns the indent in columns, with tabs advancing to the next tab stop, and the rest of the line.</summary>
    public static int Indentation(ReadOnlySpan<char> line, out ReadOnlySpan<char> content)
    {
        var columns = 0;
        var index = 0;
        while (index < line.Length && line[index] is ' ' or '\t')
        {
            columns += line[index] == '\t' ? TabStop - (columns % TabStop) : 1;
            index++;
        }

        content = line[index..];
        return columns;
    }

    public static int RunLength(ReadOnlySpan<char> span, char character)
    {
        // Most lines do not start with the character, and the scanner asks on every line.
        if (span.IsEmpty || span[0] != character)
        {
            return 0;
        }

        var length = span.IndexOfAnyExcept(character);
        return length < 0 ? span.Length : length;
    }
}
