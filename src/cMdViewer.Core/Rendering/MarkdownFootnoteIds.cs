using Markdig.Extensions.Footnotes;
using Markdig.Syntax;

namespace cMdViewer.Core.Rendering;

/// <summary>Carries a chunk's footnote id prefix from its parsed document to the footnote renderers, so ids stay unique across chunks.</summary>
internal static class MarkdownFootnoteIds
{
    private static readonly object PrefixKey = new();

    public static void SetPrefix(MarkdownDocument document, string prefix) => document.SetData(PrefixKey, prefix);

    public static string PrefixOf(FootnoteGroup? group) => group?.Parent?.GetData(PrefixKey) as string ?? string.Empty;
}
