using System.Text;
using System.Text.RegularExpressions;
using cMdViewer.Core.Rendering;
using Markdig;

namespace cMdViewer.Tests;

/// <summary>Differential tests: a chunked render must produce the same blocks as one Markdig parse of the whole text.</summary>
public sealed partial class MarkdownChunkerTests
{
    private const int FillerChars = 300 * 1024;
    private const string SplitHeading = "# Real heading";
    private const int FuzzSeed = 20261015;
    private const int FuzzDocuments = 400;
    private const int MinFuzzLines = 5;
    private const int MaxFuzzLines = 60;

    // A target of one character makes every heading the scanner thinks is safe a split point.
    private const int SplitAtEveryHeading = 1;

    private static readonly MarkdownPipeline Pipeline = MarkdownPipelineFactory.Create();

    // Lines that open, close, or fake every block the scanner tracks; definition lists are left out because Markdig parses them in ways no line scanner can follow.
    private static readonly string[] FuzzLines =
    [
        "# Heading", "## Sub heading", "para text", "more text", "", "", "", "   ",
        "```", "```js", "~~~", "````", "``` x`y", "```x``` inline", "\t```", "    ```", "   ```", "  \t```", "~~~ a`b",
        "$$", "$$$", "$$ x",
        "<!--", "-->", "<!-- c -->", "<pre>", "</pre>", "<script>", "</script>", "<style>", "<textarea>", "</textarea>",
        "<?php", "?>", "<!DOCTYPE html", ">", "<![CDATA[", "]]>",
        "<div>", "</div>", "<span>", "<a href=\"x\">", "<details>", "<summary>S</summary>", "<a name=\"x\"></a>",
        ":::", "::: note", "::::", ":::: warn", "    :::", " ::: x",
        "> quote", "> ```", "    indented code", "---", "===", "***", "--", "-", "...", "| a | b |", "|---|---|",
        "- item", "1. one", "2. two", "  - nested", "- ```", "  ```", "   ```", "  code", "1.", "* * *", "- <!--", "  -->",
        "  <div>", "lazy line", "    - deep", "\t- tab item", "-\t```",
    ];

    private static readonly string[] LineEndings = ["\n", "\r\n", "\r"];

    public static TheoryData<string, string> SplitTraps => new()
    {
        // An inline triple-backtick span used to flip the fence parity for the rest of the file.
        { "inline code span", "```x``` is inline code, not a fence.\n\n" + Filler(FillerChars, "\n") + "```\n# install deps\npip install foo\n```\n\n" },
        { "tab-indented fence", "    indented code\n\t```\n    more indented\n\n" + Filler(FillerChars, "\n") + "```\n# comment line\necho hi\n```\n\n" },
        { "closing fence indented four spaces", Filler(FillerChars, "\n") + "```\ncode\n    ```\n# still code\n```\n\n" },
        { "html comment", Filler(FillerChars, "\n") + "<!--\n# Hidden heading\nhidden text\n-->\n\n" },
        { "pre block with a blank line", Filler(FillerChars, "\n") + "<pre>\n\n# not a heading\n</pre>\n\n" },
        { "script block", Filler(FillerChars, "\n") + "<script>\n\n# not a heading\n</script>\n\n" },
        { "cdata", Filler(FillerChars, "\n") + "<![CDATA[\n\n# not a heading\n]]>\n\n" },
        { "lone tag html block", Filler(FillerChars, "\n") + "<span>\n# raw text\n\n" },
        { "custom container", Filler(FillerChars, "\n") + "::: note\n# Inside the note\n\ntext\n:::\n\n" },
        { "container closing a fence", Filler(FillerChars, "\n") + "::: note\n```\n:::\n\nAfter the container.\n\n" },
        { "list item fence closed by an outdent", Filler(FillerChars, "\n") + "- item\n  ```\n  code\n```\n# Inside the second fence\n```\n\n" },
        { "definition item", Filler(FillerChars, "\n") + "Term\n:   Definition\n# Inside the definition\n\n" },
        { "math block", Filler(FillerChars, "\n") + "$$\n# not a heading\n$$\n\n" },
        { "empty sibling item before an indented container", Filler(FillerChars, "\n") + "- item\n-\n ::: x\n# Inside the container\n:::\n\n" },
        { "lone marker after a paragraph is text", Filler(FillerChars, "\n") + "para\n\n-\n   ```\n# Inside the fence\n```\n\n" },
        { "empty item ended by a blank line", Filler(FillerChars, "\n") + "<div>x</div>\n\n-\n\n  ```\n# Inside the fence\n```\n\n" },
    };

    [Theory]
    [MemberData(nameof(SplitTraps))]
    public void HugeDocument_SplitsOnlyAtTheRealHeading_AndRendersLikeOneParse(string trap, string prefix)
    {
        var markdown = prefix + SplitHeading + "\n\nTail paragraph.\n";

        var chunks = MarkdownChunker.Split(markdown).ToList();

        Assert.True(chunks.Count == 2, $"{trap}: expected one split, got {chunks.Count} chunks.");
        Assert.Equal(markdown.IndexOf(SplitHeading, StringComparison.Ordinal), chunks[1].StartOffset);
        Assert.Equal(SingleParse(markdown), ChunkedRender(markdown));
    }

    [Fact]
    public void HugeDocument_SharesOnlyRealLinkDefinitions_WithOtherChunks()
    {
        var markdown = "Links: [real], [continued] and [x].\n\n" + Filler(FillerChars, "\n")
            + SplitHeading + "\n\nSome text\n[continued]: /continued\n\n[x]: not a valid definition line\n\n[real]: /real \"Title\"\n";

        Assert.Equal(2, MarkdownChunker.Split(markdown).Count());
        Assert.Equal(SingleParse(markdown), ChunkedRender(markdown));
    }

    [Fact]
    public void HugeDocument_WithCarriageReturnLineEndings_IsStillChunked()
    {
        var markdown = Filler(FillerChars, "\r") + SplitHeading + "\r\rTail paragraph.\r";

        var chunks = MarkdownChunker.Split(markdown).ToList();

        Assert.Equal(2, chunks.Count);
        Assert.Equal(markdown.IndexOf(SplitHeading, StringComparison.Ordinal), chunks[1].StartOffset);
        Assert.Equal(SingleParse(markdown), ChunkedRender(markdown));
    }

    [Fact]
    public void HugeDocument_KeepsFrontMatterWhole()
    {
        var markdown = "---\ntitle: Notes\n# a yaml comment\n---\n\n" + Filler(FillerChars, "\n") + SplitHeading + "\n\nTail.\n";

        Assert.Equal(2, MarkdownChunker.Split(markdown).Count());
        Assert.Equal(SingleParse(markdown), ChunkedRender(markdown));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RandomDocuments_SplitAtEveryHeading_RenderLikeOneParse(int lineEnding)
    {
        var random = new Random(FuzzSeed + lineEnding);
        var ending = LineEndings[lineEnding];
        for (var index = 0; index < FuzzDocuments; index++)
        {
            // A leading paragraph keeps Markdig's front matter detection out of play.
            var builder = new StringBuilder("Intro").Append(ending).Append(ending);
            var lines = random.Next(MinFuzzLines, MaxFuzzLines);
            for (var line = 0; line < lines; line++)
            {
                builder.Append(FuzzLines[random.Next(FuzzLines.Length)]).Append(ending);
            }

            var markdown = builder.ToString();
            var chunked = Normalize(string.Concat(MarkdownChunker.Split(markdown, SplitAtEveryHeading, int.MaxValue).Select(chunk => Markdown.ToHtml(chunk.Text, Pipeline))));
            Assert.True(SingleParse(markdown) == chunked, $"Chunked render differs for:\n{markdown}");
        }
    }

    private static string SingleParse(string markdown) => Normalize(Markdown.ToHtml(markdown, Pipeline));

    private static string ChunkedRender(string markdown) =>
        Normalize(string.Concat(new MarkdownDocumentRenderer().Render(markdown, CancellationToken.None).Select(section => section.Html)));

    // The renderer adds heading ids and lazy image loading on top of what Markdig writes.
    private static string Normalize(string html) =>
        LazyLoadingPattern().Replace(HeadingIdPattern().Replace(html.Replace("\r\n", "\n"), "$1"), string.Empty);

    private static string Filler(int chars, string newline)
    {
        var builder = new StringBuilder();
        for (var index = 0; builder.Length < chars; index++)
        {
            builder.Append("Paragraph ").Append(index).Append(" lorem ipsum dolor sit amet, consectetur adipiscing elit.").Append(newline).Append(newline);
        }

        return builder.ToString();
    }

    [GeneratedRegex("(<h[1-6]) id=\"[^\"]*\"")]
    private static partial Regex HeadingIdPattern();

    [GeneratedRegex(" loading=\"lazy\"")]
    private static partial Regex LazyLoadingPattern();
}
