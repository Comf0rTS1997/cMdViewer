using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace cMdViewer.Editor;

/// <summary>Colors the Markdown of the lines on screen; lines that are not drawn are never looked at, so its cost does not grow with the document.</summary>
internal sealed class MarkdownEditorColorizer : DocumentColorizingTransformer
{
    private readonly List<MarkdownEditorSpan> spans = [];
    private readonly Dictionary<MarkdownEditorSpanKind, Action<VisualLineElement>> appliers = [];
    private MarkdownEditorFenceTracker? fences;
    private MarkdownEditorPalette? palette;

    /// <summary>Follows the fences of the document now in the editor.</summary>
    public void Attach(MarkdownEditorFenceTracker tracker) => fences = tracker;

    /// <summary>Takes the colors and the font whose bold and italic faces the headings and emphasis use.</summary>
    public void SetStyle(MarkdownEditorPalette newPalette, FontFamily fontFamily)
    {
        palette = newPalette;
        appliers.Clear();
        foreach (var (kind, brush) in newPalette.Spans)
        {
            appliers[kind] = CreateApplier(kind, brush, fontFamily, newPalette.CodeSpanBackground);
        }
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (palette is null || fences is null || line.Length == 0)
        {
            return;
        }

        var length = Math.Min(line.Length, MarkdownEditorLineScanner.MaxScannedChars);
        var text = CurrentContext.GetText(line.Offset, length);
        spans.Clear();
        var next = MarkdownEditorLineScanner.Scan(text.Text.AsSpan(text.Offset, text.Count), fences.StateAtStart(line.LineNumber), spans);
        fences.Remember(line.LineNumber, next);
        foreach (var span in spans)
        {
            var start = line.Offset + span.Start;
            ChangeLinePart(start, start + span.Length, appliers[span.Kind]);
        }
    }

    private static Action<VisualLineElement> CreateApplier(MarkdownEditorSpanKind kind, Brush foreground, FontFamily fontFamily, Brush codeBackground)
    {
        var typeface = TypefaceFor(kind, fontFamily);
        var background = kind == MarkdownEditorSpanKind.CodeSpan ? codeBackground : null;
        return element =>
        {
            element.TextRunProperties.SetForegroundBrush(foreground);
            if (typeface is not null)
            {
                element.TextRunProperties.SetTypeface(typeface);
            }

            if (background is not null)
            {
                element.TextRunProperties.SetBackgroundBrush(background);
            }
        };
    }

    private static Typeface? TypefaceFor(MarkdownEditorSpanKind kind, FontFamily fontFamily) => kind switch
    {
        MarkdownEditorSpanKind.Heading or MarkdownEditorSpanKind.Strong =>
            new Typeface(fontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
        MarkdownEditorSpanKind.Emphasis =>
            new Typeface(fontFamily, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal),
        _ => null,
    };
}
