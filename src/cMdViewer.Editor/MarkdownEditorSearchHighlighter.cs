using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace cMdViewer.Editor;

/// <summary>Marks every occurrence of the search term in the lines on screen, so its cost does not grow with the document.</summary>
internal sealed class MarkdownEditorSearchHighlighter : DocumentColorizingTransformer
{
    private readonly List<(int Start, int Length)> matches = [];
    private string term = string.Empty;
    private Action<VisualLineElement>? mark;

    /// <summary>Takes the term to mark, which may be empty; false when it is the one already marked, so nothing needs to be drawn again.</summary>
    public bool SetTerm(string newTerm)
    {
        if (string.Equals(term, newTerm, StringComparison.Ordinal))
        {
            return false;
        }

        term = newTerm;
        return true;
    }

    public void SetBrush(Brush brush) => mark = element => element.TextRunProperties.SetBackgroundBrush(brush);

    /// <summary>Finds the places where the term occurs in the text, ignoring case, without overlapping.</summary>
    internal static void FindMatches(ReadOnlySpan<char> text, string term, List<(int Start, int Length)> found)
    {
        var from = 0;
        while (term.Length > 0 && from <= text.Length - term.Length)
        {
            var at = text[from..].IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                return;
            }

            found.Add((from + at, term.Length));
            from += at + term.Length;
        }
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (term.Length == 0 || mark is null || line.Length < term.Length)
        {
            return;
        }

        var length = Math.Min(line.Length, MarkdownEditorLineScanner.MaxScannedChars);
        var text = CurrentContext.GetText(line.Offset, length);
        matches.Clear();
        FindMatches(text.Text.AsSpan(text.Offset, text.Count), term, matches);
        foreach (var (start, matchLength) in matches)
        {
            var offset = line.Offset + start;
            ChangeLinePart(offset, offset + matchLength, mark);
        }
    }
}
