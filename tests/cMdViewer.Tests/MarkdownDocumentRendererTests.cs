using System.Text.RegularExpressions;
using cMdViewer.Core.Rendering;
using Markdig;

namespace cMdViewer.Tests;

public sealed class MarkdownDocumentRendererTests
{
    // Mirrors the renderer's section hard limit.
    private const int SectionHardLimit = 64 * 1024;
    private const int DetailsTopics = 600;

    private readonly MarkdownDocumentRenderer renderer = new();

    private string Html(string markdown) =>
        string.Concat(renderer.Render(markdown, CancellationToken.None).Select(section => section.Html)).Replace("\r\n", "\n");

    private IReadOnlyList<MarkdownHeading> Headings(string markdown) =>
        renderer.Render(markdown, CancellationToken.None).SelectMany(section => section.Headings).ToList();

    [Fact]
    public void Headings_KnowTheirSourceLines()
    {
        const string markdown = "# One\n\ntext\n\n## Two\r\nmore\r\n\nSetext\n======\n\n```\n# not a heading\n```\n\n### Three\n";

        var lines = Headings(markdown).Select(heading => (heading.Text, heading.Line)).ToArray();

        Assert.Equal([("One", 0), ("Two", 4), ("Setext", 7), ("Three", 14)], lines);
    }

    [Fact]
    public void Headings_KeepTheirLinesAcrossChunksOfTheDocument()
    {
        var builder = new System.Text.StringBuilder();
        var expected = new List<(string Text, int Line)>();
        var line = 0;
        for (var topic = 0; topic < 60; topic++)
        {
            expected.Add(($"Topic {topic}", line));
            builder.Append("## Topic ").Append(topic).Append('\n').Append('\n');
            line += 2;
            for (var paragraph = 0; paragraph < 4; paragraph++)
            {
                builder.Append("Words that make the topic long enough to need several chunks of its own.\n\n");
                line += 2;
            }
        }

        var small = new MarkdownDocumentRenderer(400, 800);
        var headings = small.Render(builder.ToString(), CancellationToken.None).SelectMany(section => section.Headings).ToList();

        Assert.Equal(expected, headings.Select(heading => (heading.Text, heading.Line)));
    }

    [Fact]
    public void HeadingsOfLaterChunks_AreNotShiftedByTheDefinitionsTheChunkStartsWith()
    {
        var builder = new System.Text.StringBuilder("[ref]: https://example.com\n\n");
        var expected = new List<(string Text, int Line)>();
        var line = 2;
        for (var topic = 0; topic < 40; topic++)
        {
            expected.Add(($"Topic {topic}", line));
            builder.Append("## Topic ").Append(topic).Append("\n\n");
            line += 2;
            for (var paragraph = 0; paragraph < 4; paragraph++)
            {
                builder.Append("Words that make the topic long enough to need several chunks of its own, see [the ref].\n\n");
                line += 2;
            }
        }

        var small = new MarkdownDocumentRenderer(400, 800);
        var headings = small.Render(builder.ToString(), CancellationToken.None).SelectMany(section => section.Headings).ToList();

        Assert.Equal(expected, headings.Select(heading => (heading.Text, heading.Line)));
    }

    [Fact]
    public void HeadingsOfAWindowedDocument_HaveNoSourceLine()
    {
        var windowed = renderer.OpenWindowed("# One\n\ntext\n\n## Two\n", CancellationToken.None);

        var first = windowed.RenderFirstChunk(CancellationToken.None);

        Assert.All(first.Headings, heading => Assert.Equal(MarkdownHeading.NoLine, heading.Line));
    }

    [Fact]
    public void ASourceLine_IsNotPartOfAHeadingsIdentity()
    {
        var here = new MarkdownHeading(2, "Title", "title") { Line = 3 };
        var there = new MarkdownHeading(2, "Title", "title") { Line = 90 };

        Assert.Equal(here, there);
        Assert.Equal(here.GetHashCode(), there.GetHashCode());
        Assert.NotEqual(here, new MarkdownHeading(2, "Title", "title-1"));
    }

    [Fact]
    public void FencedCode_IsWrappedInCardWithLanguageLabelAndCopyButton()
    {
        var html = Html("```csharp\nvar x = 1 < 2;\n```");

        Assert.Contains("class=\"code-block\"", html);
        Assert.Contains("<span class=\"code-lang\">C#</span>", html);
        Assert.Contains("class=\"code-copy\"", html);
        Assert.Contains("<code class=\"language-csharp\">var x = 1 &lt; 2;", html);
    }

    [Fact]
    public void FencedCode_WithoutLanguage_StillRendersCard()
    {
        var html = Html("```\nplain\n```");

        Assert.Contains("class=\"code-block\"", html);
        Assert.Contains("<span class=\"code-lang\">Text</span>", html);
        Assert.Contains("<pre><code>plain", html);
    }

    [Fact]
    public void IndentedCode_RendersCard()
    {
        Assert.Contains("class=\"code-block\"", Html("para\n\n    indented"));
    }

    [Theory]
    [InlineData("mermaid", "mermaid")]
    [InlineData("dot", "graphviz")]
    [InlineData("graphviz", "graphviz")]
    public void DiagramFences_RenderAsDiagramContainers(string fence, string kind)
    {
        var html = Html($"```{fence}\ngraph TD; A-->B;\n```");

        Assert.Contains($"data-kind=\"{kind}\"", html);
        Assert.Contains("A--&gt;B;", html);
        Assert.DoesNotContain("code-block", html);
    }

    [Fact]
    public void MathFence_RendersAsDisplayMath()
    {
        var html = Html("```math\nE=mc^2\n```");

        Assert.Contains("<div class=\"math\">\\[", html);
        Assert.Contains("E=mc^2", html);
    }

    [Fact]
    public void PipeTable_IsWrappedInScrollContainerWithAlignment()
    {
        var html = Html("| a | b |\n|---|--:|\n| 1 | 2 |");

        Assert.Contains("<div class=\"table-wrap\">", html);
        Assert.Contains("<table>", html);
        Assert.Contains("<th style=\"text-align: right;\">b</th>", html);
        Assert.Contains("</table>\n</div>", html);
    }

    [Fact]
    public void GridTable_IsWrapped()
    {
        var html = Html("+---+---+\n| a | b |\n+===+===+\n| 1 | 2 |\n+---+---+");

        Assert.Contains("class=\"table-wrap\"", html);
        Assert.Contains("<th>a</th>", html);
    }

    [Fact]
    public void Headings_AreCollectedWithGitHubStyleIds()
    {
        var headings = Headings("# Hello *World*\n\n## Hello World\n\n### `code` title");

        Assert.Collection(
            headings,
            h => Assert.Equal(new MarkdownHeading(1, "Hello World", "hello-world"), h),
            h => Assert.Equal(new MarkdownHeading(2, "Hello World", "hello-world-1"), h),
            h => Assert.Equal(new MarkdownHeading(3, "code title", "code-title"), h));
    }

    [Fact]
    public void Headings_RenderWithTheirIds()
    {
        Assert.Contains("<h2 id=\"hello-world\">", Html("## Hello World"));
    }

    [Fact]
    public void DuplicateHeadings_GetUniqueIds_EvenWhenAnExplicitSuffixCollides()
    {
        var headings = Headings("# Dup\n\n# Dup\n\n# Dup 1\n\n# Dup\n");

        Assert.Equal(["dup", "dup-1", "dup-1-1", "dup-2"], headings.Select(heading => heading.Id));
    }

    [Fact]
    public void Images_AreLazyLoaded()
    {
        Assert.Contains("loading=\"lazy\"", Html("![alt](pic.png)"));
    }

    [Fact]
    public void LargeDocument_IsSplitIntoSectionsThatReassembleLosslessly()
    {
        var markdown = string.Concat(Enumerable.Range(0, 3000).Select(i => $"## Heading {i}\n\nParagraph {i} with some text.\n\n"));

        var sections = renderer.Render(markdown, CancellationToken.None).ToList();

        Assert.True(sections.Count > 1);
        Assert.Equal(3000, sections.Sum(section => section.Headings.Count));
        Assert.Equal(3000, Regex.Matches(string.Concat(sections.Select(section => section.Html)), "<h2 id=").Count);
        Assert.Equal(1.0, sections[^1].Progress);
        Assert.True(sections.Zip(sections.Skip(1)).All(pair => pair.First.Progress <= pair.Second.Progress));
    }

    [Fact]
    public void HugeDocument_IsChunked_KeepsHeadingIdsUnique_AndNeverSplitsInsideFences()
    {
        var part = "## Repeated\n\ntext\n\n```text\n# not a heading\n\n## still code\n```\n\n";
        var markdown = string.Concat(Enumerable.Repeat(part, 40_000));

        var sections = renderer.Render(markdown, CancellationToken.None).ToList();
        var headings = sections.SelectMany(section => section.Headings).ToList();

        Assert.Equal(40_000, headings.Count);
        Assert.Equal(40_000, headings.Select(heading => heading.Id).Distinct().Count());
        var html = string.Concat(sections.Select(section => section.Html));
        Assert.Equal(40_000, Regex.Matches(html, "class=\"code-block\"").Count);
        Assert.DoesNotContain("<h1", html);
    }

    [Fact]
    public void HugeDocument_ResolvesReferencesDefinedInALaterChunk()
    {
        var filler = string.Concat(Enumerable.Repeat("## Filler\n\n" + new string('x', 400) + "\n\n", 1500));
        var markdown = "See [the docs][docs] and note[^n].\n\n" + filler + "[docs]: https://example.com/docs\n[^n]: A footnote.\n";

        var html = Html(markdown);

        Assert.Contains("href=\"https://example.com/docs\"", html);
        Assert.Contains("A footnote.", html);
    }

    [Fact]
    public void HugeDocument_ListsEachFootnoteOnlyWhereItIsReferenced_WithUniqueIdsThatResolve()
    {
        var filler = string.Concat(Enumerable.Repeat("Filler paragraph with enough words to take up some room.\n\n", 5000));
        var markdown = "# Part 1\n\nSee note[^a] and again[^a].\n\n[^a]: Note A.\n\n" + filler
            + "# Part 2\n\nSee other[^b] and the shared[^shared].\n\n" + filler
            + "# Part 3\n\nNo footnotes here, but the shared one again[^shared].\n\n[^b]: Note B.\n[^shared]: Shared note.\n[^unused]: Never referenced.\n";

        var html = Html(markdown);

        Assert.True(renderer.Render(markdown, CancellationToken.None).Count() > 1);
        var ids = Regex.Matches(html, " id=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var target in Regex.Matches(html, "href=\"#(fn(?:ref)?:[^\"]+)\"").Select(match => match.Groups[1].Value))
        {
            Assert.Contains(target, ids);
        }

        Assert.Single(Regex.Matches(html, "Note A\\."));
        Assert.Single(Regex.Matches(html, "Note B\\."));
        Assert.Equal(2, Regex.Matches(html, "Shared note\\.").Count);
        Assert.DoesNotContain("Never referenced.", html);
        Assert.Equal(3, Regex.Matches(html, "class=\"footnotes\"").Count);
        Assert.DoesNotMatch("<ol>\\s*</ol>", html);
    }

    [Fact]
    public void HugeDocument_KeepsSharedDefinitionsApart_SoALinkDefinitionIsNotReadAsFootnoteText()
    {
        var filler = string.Concat(Enumerable.Repeat("## Filler\n\n" + new string('x', 400) + "\n\n", 1500));
        var markdown = "See [the docs][docs] and note[^n].\n\n" + filler + "[^n]: A footnote.\n\n[docs]: https://example.com/docs\n";

        var firstSection = renderer.Render(markdown, CancellationToken.None).First().Html;

        Assert.Contains("href=\"https://example.com/docs\"", firstSection);
        Assert.DoesNotContain("[docs]:", Html(markdown));
    }

    [Fact]
    public void UnreferencedFootnotes_LeaveNoEmptyFootnoteList()
    {
        Assert.DoesNotContain("footnotes", Html("Text without references.\n\n[^a]: Unused note.\n"));
    }

    [Fact]
    public void Footnotes_InASingleChunk_RenderExactlyAsMarkdigDoes()
    {
        const string markdown = "A[^a] B[^b] again[^a] and[^named].\n\n[^a]: Note A\n\n    second paragraph\n\n[^b]: Note B with `code`\n[^named]: Named note\n";
        var reference = new MarkdownPipelineBuilder().UseFootnotes().Build();

        Assert.Equal(Markdown.ToHtml(markdown, reference).Replace("\r\n", "\n"), Html(markdown));
    }

    [Fact]
    public void Sections_KeepAnOpenDetailsBlock_AndEverythingInsideIt_Together()
    {
        var markdown = "# Intro\n\n<details><summary>More</summary>\n\n" + HeadingsAndParagraphs(DetailsTopics) + "</details>\n\n## After\n\nText.\n";

        var sections = renderer.Render(markdown, CancellationToken.None).ToList();

        var opening = sections.FindIndex(section => section.Html.Contains("<details>", StringComparison.Ordinal));
        var closing = sections.FindIndex(section => section.Html.Contains("</details>", StringComparison.Ordinal));
        Assert.True(opening >= 0, "The details block is missing.");
        Assert.Equal(opening, closing);
        Assert.True(sections[opening].Html.Length > SectionHardLimit, "The details content was not long enough to need several sections.");
    }

    [Fact]
    public void Sections_StillSplitAnUnclosedDiv_OnceTheOpenHtmlLimitIsReached()
    {
        var paragraph = "A paragraph inside a div that is never closed, long enough to add up quickly.\n\n";
        var markdown = "<div>\n\n" + string.Concat(Enumerable.Repeat(paragraph, (MarkdownDocumentRenderer.OpenHtmlSectionLimit * 3 / 2) / paragraph.Length));

        var sections = renderer.Render(markdown, CancellationToken.None).ToList();

        Assert.Equal(2, sections.Count);
        Assert.True(sections[0].Html.Length >= MarkdownDocumentRenderer.OpenHtmlSectionLimit);
    }

    [Fact]
    public void Sections_SplitAtTheUsualLimits_WhenRawHtmlBetweenBlocksIsClosed()
    {
        var markdown = "<details><summary>Short</summary>\n\nHidden text.\n\n</details>\n\n<div class=\"note\">Inline <span>html</span></div>\n\n<div/>\n\n<!-- <div> -->\n\n"
            + HeadingsAndParagraphs(DetailsTopics);

        var sections = renderer.Render(markdown, CancellationToken.None).ToList();

        Assert.True(sections.Count > 4, $"Expected the usual sections, got {sections.Count}.");
        Assert.All(sections, section => Assert.True(section.Html.Length < 2 * SectionHardLimit));
    }

    private static string HeadingsAndParagraphs(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(index => $"## Topic {index}\n\nParagraph {index} with enough words to fill the section quickly, lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt.\n\n"));

    [Fact]
    public void Sections_CanBeEnumeratedMoreThanOnce()
    {
        var sections = renderer.Render("# a\n\ntext", CancellationToken.None);

        Assert.Equal(sections.Select(section => section.Html), sections.Select(section => section.Html));
    }

    [Fact]
    public void Alerts_TaskLists_Footnotes_AndMath_AreSupported()
    {
        var html = Html("> [!NOTE]\n> hi\n\n- [x] done\n\nText[^1]\n\n[^1]: Note\n\n$x^2$");

        Assert.Contains("markdown-alert-note", html);
        Assert.Contains("type=\"checkbox\"", html);
        Assert.Contains("class=\"footnotes\"", html);
        Assert.Contains("class=\"math\"", html);
    }

    [Fact]
    public void Render_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => renderer.Render("# a", cts.Token).ToList());
    }
}
