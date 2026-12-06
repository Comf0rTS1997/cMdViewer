using System.Windows;
using cMdViewer.Core.Rendering;

namespace cMdViewer.ViewModels;

/// <summary>One heading in the outline sidebar.</summary>
public sealed class OutlineItem
{
    private const double BaseIndent = 4;
    private const double IndentPerLevel = 14;
    private const string UntitledText = "(untitled)";

    // Document title and section headings stand out; deeper levels read as sub-entries.
    private const int MaxTopLevel = 2;

    public OutlineItem(MarkdownHeading heading)
    {
        Id = heading.Id;
        Text = TextFor(heading);
        Level = heading.Level;
        Line = heading.Line;
        Indent = new Thickness(BaseIndent + (heading.Level - 1) * IndentPerLevel, 0, 0, 0);
    }

    /// <summary>What the outline shows for the heading, which tells whether an item still stands for it.</summary>
    public static string TextFor(MarkdownHeading heading) => string.IsNullOrWhiteSpace(heading.Text) ? UntitledText : heading.Text;

    public string Id { get; }

    public string Text { get; }

    public int Level { get; }

    /// <summary>Zero-based source line of the heading, or <see cref="MarkdownHeading.NoLine"/> when unknown.</summary>
    public int Line { get; set; }

    public Thickness Indent { get; }

    public bool IsTopLevel => Level <= MaxTopLevel;
}
