using cMdViewer.Editor;

namespace cMdViewer.Tests;

public sealed class MarkdownEditorLineScannerTests
{
    private static List<MarkdownEditorSpan> Scan(string line)
    {
        var spans = new List<MarkdownEditorSpan>();
        MarkdownEditorLineScanner.Scan(line, MarkdownEditorFence.None, spans);
        return spans;
    }

    private static string Text(string line, MarkdownEditorSpan span) => line.Substring(span.Start, span.Length);

    [Theory]
    [InlineData("# Title")]
    [InlineData("###### Deep")]
    [InlineData("   ## Indented a little")]
    [InlineData("#")]
    public void Heading_ColorsTheWholeLine(string line)
    {
        var span = Assert.Single(Scan(line));

        Assert.Equal(MarkdownEditorSpanKind.Heading, span.Kind);
        Assert.Equal(line, Text(line, span));
    }

    [Theory]
    [InlineData("#hashtag")]
    [InlineData("####### seven")]
    [InlineData("    # indented code")]
    public void NotAHeading_IsNotColoredAsOne(string line) =>
        Assert.DoesNotContain(Scan(line), span => span.Kind == MarkdownEditorSpanKind.Heading);

    [Theory]
    [InlineData("---")]
    [InlineData("***")]
    [InlineData("* * *")]
    [InlineData("___")]
    public void Rule_ColorsTheWholeLine(string line) =>
        Assert.Equal(MarkdownEditorSpanKind.Rule, Assert.Single(Scan(line)).Kind);

    [Fact]
    public void SetextUnderline_IsAHeadingLine() =>
        Assert.Equal(MarkdownEditorSpanKind.Heading, Assert.Single(Scan("=====")).Kind);

    [Fact]
    public void Quote_ColorsEachMarkerAndStillScansTheText()
    {
        const string line = "> > some `code` here";

        var spans = Scan(line);

        Assert.Equal(2, spans.Count(span => span.Kind == MarkdownEditorSpanKind.Quote));
        Assert.Equal("`code`", Text(line, Assert.Single(spans, span => span.Kind == MarkdownEditorSpanKind.CodeSpan)));
    }

    [Theory]
    [InlineData("- item", "-")]
    [InlineData("  * nested", "*")]
    [InlineData("+ plus", "+")]
    [InlineData("12. numbered", "12.")]
    [InlineData("3) paren", "3)")]
    public void ListMarker_IsColoredAlone(string line, string marker)
    {
        var span = Assert.Single(Scan(line), candidate => candidate.Kind == MarkdownEditorSpanKind.ListMarker);

        Assert.Equal(marker, Text(line, span));
    }

    [Theory]
    [InlineData("-not a list")]
    [InlineData("1.5 is a number")]
    [InlineData("1234567890. too many digits")]
    public void NotAListMarker_IsNotColoredAsOne(string line) =>
        Assert.DoesNotContain(Scan(line), span => span.Kind == MarkdownEditorSpanKind.ListMarker);

    [Theory]
    [InlineData("    - nested", "-")]
    [InlineData("        * deeper", "*")]
    [InlineData("\t- tab nested", "-")]
    [InlineData("  \t1. numbered", "1.")]
    public void ANestedListMarker_IsColoredWhateverTheIndent(string line, string marker)
    {
        var span = Assert.Single(Scan(line), candidate => candidate.Kind == MarkdownEditorSpanKind.ListMarker);

        Assert.Equal(marker, Text(line, span));
    }

    [Fact]
    public void CodeSpan_NeedsAClosingRunOfTheSameLength()
    {
        const string line = "``a ` b`` and `open";

        var span = Assert.Single(Scan(line), candidate => candidate.Kind == MarkdownEditorSpanKind.CodeSpan);

        Assert.Equal("``a ` b``", Text(line, span));
    }

    [Fact]
    public void StrongAndEmphasis_AreToldApart()
    {
        const string line = "**bold** and *slanted* and __also__ and _this_";

        var spans = Scan(line);

        Assert.Equal(["**bold**", "__also__"], spans.Where(span => span.Kind == MarkdownEditorSpanKind.Strong).Select(span => Text(line, span)));
        Assert.Equal(["*slanted*", "_this_"], spans.Where(span => span.Kind == MarkdownEditorSpanKind.Emphasis).Select(span => Text(line, span)));
    }

    [Theory]
    [InlineData("snake_case_name here")]
    [InlineData("2 * 3 * 4")]
    [InlineData("a lone * star")]
    public void AnUnderscoreInAWordOrSpacedStars_AreNotEmphasis(string line) =>
        Assert.DoesNotContain(Scan(line), span => span.Kind is MarkdownEditorSpanKind.Emphasis or MarkdownEditorSpanKind.Strong);

    [Fact]
    public void Link_SplitsTextFromTarget()
    {
        const string line = "see [the docs](https://example.com/a) now";

        var spans = Scan(line);

        Assert.Equal("[the docs]", Text(line, Assert.Single(spans, span => span.Kind == MarkdownEditorSpanKind.LinkText)));
        Assert.Equal("(https://example.com/a)", Text(line, Assert.Single(spans, span => span.Kind == MarkdownEditorSpanKind.LinkTarget)));
    }

    [Fact]
    public void Image_StartsAtTheBang()
    {
        const string line = "![alt](pic.png)";

        var span = Assert.Single(Scan(line), candidate => candidate.Kind == MarkdownEditorSpanKind.LinkText);

        Assert.Equal("![alt]", Text(line, span));
    }

    [Fact]
    public void Brackets_WithoutATarget_AreNotALink() =>
        Assert.Empty(Scan("[just brackets] and more"));

    [Fact]
    public void HtmlTag_IsColoredButALessThanSignIsNot()
    {
        const string line = "a < b and <div class=\"x\"> and </div>";

        var tags = Scan(line).Where(span => span.Kind == MarkdownEditorSpanKind.HtmlTag).Select(span => Text(line, span));

        Assert.Equal(["<div class=\"x\">", "</div>"], tags);
    }

    [Fact]
    public void OpeningFence_ColorsTheLineAndReturnsTheFenceTheNextLineStartsIn()
    {
        var spans = new List<MarkdownEditorSpan>();

        var next = MarkdownEditorLineScanner.Scan("```csharp", MarkdownEditorFence.None, spans);

        Assert.Equal(MarkdownEditorSpanKind.Fence, Assert.Single(spans).Kind);
        Assert.Equal(new MarkdownEditorFence('`', 3), next);
    }

    [Fact]
    public void InsideAFence_EveryLineIsCode_AndMarkdownIsNotInterpreted()
    {
        var spans = new List<MarkdownEditorSpan>();
        var fence = new MarkdownEditorFence('`', 3);

        var next = MarkdownEditorLineScanner.Scan("# not a heading *or emphasis*", fence, spans);

        Assert.Equal(MarkdownEditorSpanKind.FencedCode, Assert.Single(spans).Kind);
        Assert.Equal(fence, next);
    }

    [Theory]
    [InlineData("```", '`', 3)]
    [InlineData("`````", '`', 3)]
    [InlineData("   ```  ", '`', 3)]
    [InlineData("~~~", '~', 3)]
    public void ClosingFence_EndsTheBlock(string line, char marker, int length)
    {
        var spans = new List<MarkdownEditorSpan>();

        var next = MarkdownEditorLineScanner.Scan(line, new MarkdownEditorFence(marker, length), spans);

        Assert.Equal(MarkdownEditorSpanKind.Fence, Assert.Single(spans).Kind);
        Assert.False(next.IsOpen);
    }

    [Theory]
    [InlineData("``", '`')]
    [InlineData("~~~", '`')]
    [InlineData("```text after", '`')]
    [InlineData("    ```", '`')]
    public void ThingsThatDoNotCloseAFence_LeaveItOpen(string line, char marker)
    {
        var fence = new MarkdownEditorFence(marker, 3);

        Assert.Equal(fence, MarkdownEditorLineScanner.Advance(line, fence));
    }

    [Theory]
    [InlineData("`` not a fence ``")]
    [InlineData("```a`b")]
    [InlineData("    ```")]
    [InlineData("``")]
    public void ThingsThatDoNotOpenAFence_StayOutsideOne(string line) =>
        Assert.False(MarkdownEditorLineScanner.Advance(line, MarkdownEditorFence.None).IsOpen);

    [Fact]
    public void ATildeFenceMayHoldBackticks() =>
        Assert.Equal(new MarkdownEditorFence('~', 3), MarkdownEditorLineScanner.Advance("~~~ with `tick`", MarkdownEditorFence.None));

    [Fact]
    public void Advance_AndScan_AgreeOnTheNextFence()
    {
        string[] lines = ["text", "```js", "code", "```", "~~~~", "x", "~~~", "~~~~", "after"];
        var viaScan = MarkdownEditorFence.None;
        var viaAdvance = MarkdownEditorFence.None;

        foreach (var line in lines)
        {
            viaScan = MarkdownEditorLineScanner.Scan(line, viaScan, []);
            viaAdvance = MarkdownEditorLineScanner.Advance(line, viaAdvance);
            Assert.Equal(viaScan, viaAdvance);
        }
    }

    [Fact]
    public void ALongLine_IsOnlyScannedUpToTheLimit()
    {
        var line = new string('a', MarkdownEditorLineScanner.MaxScannedChars) + " **late**";

        Assert.Empty(Scan(line));
    }

    [Fact]
    public void APathologicalLine_StaysFast()
    {
        var line = new string('*', MarkdownEditorLineScanner.MaxScannedChars * 2) + new string('`', 1000);
        var spans = new List<MarkdownEditorSpan>();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        MarkdownEditorLineScanner.Scan(line, MarkdownEditorFence.None, spans);

        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1));
    }
}
