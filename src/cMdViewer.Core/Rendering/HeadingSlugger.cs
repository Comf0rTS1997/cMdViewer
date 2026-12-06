using System.Globalization;
using System.Text;

namespace cMdViewer.Core.Rendering;

/// <summary>Creates GitHub-style heading ids, resolving duplicates without rescanning earlier suffixes.</summary>
internal sealed class HeadingSlugger
{
    private const string EmptySlug = "section";

    private readonly HashSet<string> used = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> nextSuffix = new(StringComparer.Ordinal);

    public string Create(string headingText)
    {
        var slug = Slugify(headingText);
        if (used.Add(slug))
        {
            return slug;
        }

        var suffix = nextSuffix.GetValueOrDefault(slug, 1);
        string candidate;
        do
        {
            candidate = $"{slug}-{suffix++}";
        }
        while (!used.Add(candidate));

        nextSuffix[slug] = suffix;
        return candidate;
    }

    private static string Slugify(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(character))
            {
                builder.Append('-');
            }
            else if (char.IsLetterOrDigit(character) || character is '-' or '_' || IsCombiningMark(character))
            {
                builder.Append(character);
            }
        }

        return builder.Length == 0 ? EmptySlug : builder.ToString();
    }

    private static bool IsCombiningMark(char character) =>
        CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
}
