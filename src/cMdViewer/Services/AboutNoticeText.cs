using System.Text;
using System.Text.RegularExpressions;

namespace cMdViewer.Services;

/// <summary>Turns the hard-wrapped lines of a license into paragraphs that wrap to the width of the window.</summary>
public static partial class AboutNoticeText
{
    private const string LineBreak = "\n";
    private const string ParagraphBreak = "\n\n";
    private const string Joiner = " ";
    private const string PunctuationThatClosesALine = ",.;:)";

    // A list item, a copyright line or a "%%" heading starts a paragraph even when no blank line comes before it.
    [GeneratedRegex(@"^(?:[*-]\s|\d+\.\s|\(?(?:[a-z]|[ivx]+)\)\s|Copyright\b|%%\s)")]
    private static partial Regex ParagraphStart();

    [GeneratedRegex(@"^[=\-*_]{3,}$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string Reflow(string text)
    {
        var paragraphs = new List<string>();
        var current = new StringBuilder();

        void EndParagraph()
        {
            if (current.Length == 0)
            {
                return;
            }

            paragraphs.Add(current.ToString());
            current.Clear();
        }

        foreach (var raw in text.ReplaceLineEndings(LineBreak).Split(LineBreak))
        {
            var line = Spaces().Replace(raw, Joiner).Trim();
            if (line.Length == 0 || Rule().IsMatch(line))
            {
                EndParagraph();
                continue;
            }

            if (ParagraphStart().IsMatch(line))
            {
                EndParagraph();
            }

            if (current.Length > 0 && !PunctuationThatClosesALine.Contains(line[0]))
            {
                current.Append(Joiner);
            }

            current.Append(line);
        }

        EndParagraph();
        return string.Join(ParagraphBreak, paragraphs);
    }
}
