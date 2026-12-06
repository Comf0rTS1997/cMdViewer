using System.Text;
using cMdViewer.Core.Rendering;

namespace cMdViewer.Tests;

/// <summary>Synthetic documents and reference renders shared by the windowed document tests.</summary>
internal static class MarkdownWindowedDocumentCorpus
{
    // A target of one character splits at every heading the scanner thinks is safe.
    private const int SplitAtEveryHeading = 1;
    private const int ModerateTarget = 600;
    private const int ModerateHard = 3000;

    // A hard limit below the target also splits between paragraphs, so chunks begin mid-section.
    private const int HardSplitTarget = 900;
    private const int HardSplitLimit = 700;

    private const int SectionCount = 120;
    private const int TitleVariants = 7;
    private const int BlockKinds = 9;
    private const int FootnoteEvery = 4;
    private const int SharedFootnoteEvery = 5;
    private const int MultiParagraphFootnoteEvery = 9;
    private const int RepeatedBlocks = 40;

    private const string InlineHeadings =
        "# Title with *emphasis* and `code`\n\ntext\n\n## A [link](https://example.com) and ![image](pic.png) here\n\ntext\n\n### Entity &amp; &copy; heading\n\ntext\n\n"
        + "#### Footnote[^a] heading\n\ntext\n\n##### Math $x^2$ heading\n\ntext\n\n###### <https://example.com/auto> heading\n\ntext\n\n[^a]: Note.\n\n";

    private const string UnicodeHeadings = "# café\n\ntext\n\n# 日本語\n\ntext\n\n#\n\ntext\n\n# !!!\n\ntext\n\n#   Ünïcode   spaced  \n\ntext\n\n";

    private const string HtmlBlocks =
        "<details><summary>More</summary>\n\n## Inside details\n\ntext\n\n</details>\n\n<!-- ## hidden heading -->\n\n<div>\n\n# Inside div\n\n</div>\n\n";

    /// <summary>The full render of a document, which a windowed render must reproduce chunk by chunk.</summary>
    internal sealed record FullRender(string Html, IReadOnlyList<MarkdownHeading> Headings);

    public static IReadOnlyList<string> LineEndings { get; } = ["\n", "\r\n", "\r"];

    public static IReadOnlyList<(int Target, int Hard)> ChunkSettings { get; } =
    [
        (SplitAtEveryHeading, int.MaxValue),
        (ModerateTarget, ModerateHard),
        (HardSplitTarget, HardSplitLimit),
    ];

    public static IReadOnlyDictionary<string, string> Documents { get; } = new Dictionary<string, string>
    {
        ["duplicate headings"] = DuplicateHeadings(),
        ["footnotes"] = Footnotes(),
        ["definitions at the end"] = DefinitionsAtTheEnd(),
        ["mixed blocks"] = MixedBlocks(),
        ["front matter"] = "---\ntitle: Notes\n# a yaml comment\n---\n\n" + Sections(SectionCount),
        ["inline heading text"] = Repeat(InlineHeadings, RepeatedBlocks),
        ["unicode and empty headings"] = Repeat(UnicodeHeadings, RepeatedBlocks),
        ["html blocks"] = Repeat(HtmlBlocks, RepeatedBlocks),
        ["unclosed fence at the end"] = Sections(SectionCount) + "[late]: /late\n\n```\nthis fence never closes\n[swallowed]: /swallowed\n",
        ["no trailing newline"] = Sections(SectionCount).TrimEnd(),
        ["only definitions"] = "[a]: /a\n[b]: /b\n[^n]: Note.\n",
    };

    public static IReadOnlyList<string> DocumentNames { get; } = [.. Documents.Keys];

    public static string WithLineEnding(string text, string lineEnding) => text.Replace("\n", lineEnding, StringComparison.Ordinal);

    public static FullRender Full(MarkdownDocumentRenderer renderer, string text)
    {
        var sections = renderer.Render(text, CancellationToken.None).ToList();
        return new FullRender(string.Concat(sections.Select(section => section.Html)), [.. sections.SelectMany(section => section.Headings)]);
    }

    public static async Task<List<MarkdownWindowedIndexedChunk>> ReadIndexAsync(MarkdownWindowedDocument document)
    {
        var batches = new List<MarkdownWindowedIndexedChunk>();
        await using var pass = document.StartIndexPass(CancellationToken.None);
        await foreach (var batch in pass)
        {
            batches.Add(batch);
        }

        return batches;
    }

    /// <summary>Renders the chunks one after the other in the given order and returns them by chunk index.</summary>
    public static async Task<MarkdownWindowedChunk[]> RenderAsync(MarkdownWindowedDocument document, IEnumerable<int> order)
    {
        var chunks = new MarkdownWindowedChunk[document.ChunkCount];
        foreach (var index in order)
        {
            chunks[index] = await document.RenderChunkAsync(index, CancellationToken.None);
        }

        return chunks;
    }

    public static string Sections(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(index => $"## Topic {index % TitleVariants}\n\nParagraph {index} with some text and a [link](https://example.com/{index}).\n\n"));

    private static string DuplicateHeadings() =>
        string.Concat(Enumerable.Range(0, SectionCount).Select(index => $"## Topic {index % TitleVariants}\n\nParagraph {index}.\n\n### Part {index % 3}\n\nMore text.\n\n"))
        + "# Dup\n\n# Dup\n\n# Dup 1\n\n# Dup\n\n# Dup 1\n";

    private static string Footnotes()
    {
        var builder = new StringBuilder("Intro[^a] and [^b].\n\n");
        for (var index = 0; index < SectionCount; index++)
        {
            builder.Append("## Topic ").Append(index % TitleVariants).Append("\n\nText").Append(index);
            AppendFootnoteReference(builder, index);
            builder.Append(".\n\n");
        }

        return builder.Append("[^a]: Note A.\n\n[^b]: Note B with `code`.\n[^shared]: Shared note.\n\n[^multi]: First paragraph.\n\n    Second paragraph of the note.\n\n[^unused]: Never referenced.\n").ToString();
    }

    private static void AppendFootnoteReference(StringBuilder builder, int index)
    {
        if (index % FootnoteEvery == 0)
        {
            builder.Append("[^a]");
        }

        if (index % SharedFootnoteEvery == 0)
        {
            builder.Append("[^shared]");
        }

        if (index % MultiParagraphFootnoteEvery == 0)
        {
            builder.Append("[^multi]");
        }
    }

    private static string DefinitionsAtTheEnd()
    {
        var sections = string.Concat(Enumerable.Range(0, SectionCount).Select(index =>
            $"## Topic {index % TitleVariants}\n\nSee [the docs][docs], [the other][ex], [implicit] and HTML number {index}.\n\n"));
        return sections + "[docs]: https://example.com/docs \"Docs\"\n[ex]: <https://example.com/x>\n[implicit]: /implicit\n*[HTML]: Hyper Text Markup Language\n";
    }

    private static string MixedBlocks()
    {
        var builder = new StringBuilder();
        for (var index = 0; index < SectionCount; index++)
        {
            builder.Append("## Topic ").Append(index % TitleVariants).Append("\n\n").Append(Block(index % BlockKinds, index)).Append("\n\n");
        }

        return builder.ToString();
    }

    private static string Block(int kind, int index) => kind switch
    {
        0 => "| a | b |\n|---|--:|\n| 1 | 2 |",
        1 => "+---+---+\n| a | b |\n+===+===+\n| 1 | 2 |\n+---+---+",
        2 => "```text\n# not a heading\n\n## still code\n```",
        3 => "$$\n# not a heading\nx^2\n$$",
        4 => "::: note\n# Inside the container\n\ntext\n:::",
        5 => "> [!NOTE]\n> ## Heading in an alert\n>\n> text",
        6 => "> ## Quoted heading\n>\n> text\n\n- item\n\n  ## Heading in an item\n\n  text",
        7 => $"Setext heading {index}\n=====\n\n![an image](pic{index}.png)",
        _ => "Term\n:   Definition with `code`\n\n<span>inline html</span> and <https://example.com/auto> and :smile:",
    };

    private static string Repeat(string block, int count) => string.Concat(Enumerable.Repeat(block, count));
}
