using System.Windows.Media;

namespace cMdViewer.Editor;

/// <summary>The brushes of the editor for one theme, frozen so drawing never copies them.</summary>
internal sealed class MarkdownEditorPalette
{
    private const byte SelectionAlpha = 0x66;
    private const byte CurrentLineAlpha = 0x14;
    private const byte CodeSpanAlpha = 0x1F;
    private const byte SearchMatchAlpha = 0x99;

    private static readonly Color LightText = Color.FromRgb(0x1F, 0x23, 0x28);
    private static readonly Color DarkText = Color.FromRgb(0xE6, 0xE6, 0xE6);
    private static readonly Color LightMuted = Color.FromRgb(0x6E, 0x77, 0x81);
    private static readonly Color DarkMuted = Color.FromRgb(0x8B, 0x94, 0x9E);
    private static readonly Color LightSearchMatch = Color.FromRgb(0xFF, 0xD3, 0x3D);
    private static readonly Color DarkSearchMatch = Color.FromRgb(0xBB, 0x80, 0x09);

    private MarkdownEditorPalette(
        Brush background,
        Brush text,
        Brush lineNumbers,
        Brush selection,
        Brush currentLine,
        Brush codeSpanBackground,
        Brush searchMatch,
        IReadOnlyDictionary<MarkdownEditorSpanKind, Brush> spans)
    {
        Background = background;
        Text = text;
        LineNumbers = lineNumbers;
        Selection = selection;
        CurrentLine = currentLine;
        CodeSpanBackground = codeSpanBackground;
        SearchMatch = searchMatch;
        Spans = spans;
    }

    public Brush Background { get; }

    public Brush Text { get; }

    public Brush LineNumbers { get; }

    public Brush Selection { get; }

    public Brush CurrentLine { get; }

    public Brush CodeSpanBackground { get; }

    public Brush SearchMatch { get; }

    public IReadOnlyDictionary<MarkdownEditorSpanKind, Brush> Spans { get; }

    public static MarkdownEditorPalette Create(bool isDark, Color background, Color accent)
    {
        var text = isDark ? DarkText : LightText;
        var muted = isDark ? DarkMuted : LightMuted;
        var searchMatch = isDark ? DarkSearchMatch : LightSearchMatch;
        var spans = new Dictionary<MarkdownEditorSpanKind, Brush>
        {
            [MarkdownEditorSpanKind.Heading] = Freeze(isDark ? Color.FromRgb(0x79, 0xC0, 0xFF) : Color.FromRgb(0x05, 0x50, 0xAE)),
            [MarkdownEditorSpanKind.Quote] = Freeze(muted),
            [MarkdownEditorSpanKind.ListMarker] = Freeze(isDark ? Color.FromRgb(0xFF, 0x7B, 0x72) : Color.FromRgb(0xCF, 0x22, 0x2E)),
            [MarkdownEditorSpanKind.Rule] = Freeze(muted),
            [MarkdownEditorSpanKind.Fence] = Freeze(isDark ? Color.FromRgb(0xD2, 0xA8, 0xFF) : Color.FromRgb(0x82, 0x50, 0xDF)),
            [MarkdownEditorSpanKind.FencedCode] = Freeze(isDark ? Color.FromRgb(0xA5, 0xD6, 0xFF) : Color.FromRgb(0x0A, 0x30, 0x69)),
            [MarkdownEditorSpanKind.CodeSpan] = Freeze(isDark ? Color.FromRgb(0xA5, 0xD6, 0xFF) : Color.FromRgb(0x0A, 0x30, 0x69)),
            [MarkdownEditorSpanKind.Emphasis] = Freeze(text),
            [MarkdownEditorSpanKind.Strong] = Freeze(text),
            [MarkdownEditorSpanKind.LinkText] = Freeze(accent),
            [MarkdownEditorSpanKind.LinkTarget] = Freeze(muted),
            [MarkdownEditorSpanKind.HtmlTag] = Freeze(isDark ? Color.FromRgb(0x7E, 0xE7, 0x87) : Color.FromRgb(0x11, 0x63, 0x29)),
        };

        return new MarkdownEditorPalette(
            Freeze(background),
            Freeze(text),
            Freeze(muted),
            Freeze(Color.FromArgb(SelectionAlpha, accent.R, accent.G, accent.B)),
            Freeze(Color.FromArgb(CurrentLineAlpha, text.R, text.G, text.B)),
            Freeze(Color.FromArgb(CodeSpanAlpha, muted.R, muted.G, muted.B)),
            Freeze(Color.FromArgb(SearchMatchAlpha, searchMatch.R, searchMatch.G, searchMatch.B)),
            spans);
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
