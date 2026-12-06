using System.Collections.Frozen;

namespace cMdViewer.Core.Documents;

/// <summary>File extensions the viewer treats as Markdown.</summary>
public static class DocumentFileTypes
{
    public static IReadOnlyList<string> MarkdownExtensions { get; } =
        [".md", ".markdown", ".mdown", ".mkdn", ".mkd", ".mdwn", ".mdtxt", ".mdtext"];

    private static readonly FrozenSet<string> MarkdownExtensionSet =
        MarkdownExtensions.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsMarkdown(string path) => MarkdownExtensionSet.Contains(Path.GetExtension(path));
}
