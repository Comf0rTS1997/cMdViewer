using System.Text;
using cMdViewer.Core.Rendering;

namespace cMdViewer.Tests;

/// <summary>Slicing the scan must find exactly the definitions one scan of the whole text finds.</summary>
public sealed class MarkdownDefinitionCollectorTests
{
    // One-character slices put a slice start after every heading that follows a blank line.
    private const int TinySlice = 1;
    private const int ManySlices = 64;
    private const int WholeText = int.MaxValue;
    private const int OneSlice = 1;
    private const int FuzzSeed = 20261021;
    private const int FuzzDocuments = 600;
    private const int MinFuzzLines = 10;
    private const int MaxFuzzLines = 80;
    private const int MaxDefinitions = 2000;
    private const int LongDefinitionChars = 1500;

    // Enough long definitions to add up past the shared limit.
    private const int LongDefinitionCount = 50;

    // Headings after blank lines start slices; the rest open, close or fake every block a slice could start inside.
    private static readonly string[] FuzzLines =
    [
        "", "", "", "# Heading", "## Heading two", "# Heading", "para text", "more text",
        "[a]: /a", "[b]: /b \"Title\"", "[c]: <x y>", "[^n]: A note.", "*[HTML]: Hyper Text", "[x]: not a definition line", "  [d]: /d",
        "```", "~~~", "````", "```js", "    indented", "\t```", "$$",
        "<!--", "-->", "<pre>", "</pre>", "<div>", "</div>", "<?php", "?>",
        ":::", "::: note", "::::", "- item", "1. one", "  - nested", "-", "> quote", "> [q]: /q",
        "Term", ":   Definition", "---", "===", "***", "| a | b |",
    ];

    private static readonly string[] LineEndings = ["\n", "\r\n", "\r"];

    public static TheoryData<string, string> SliceTraps => new()
    {
        { "fenced code", "Intro.\n\n```\n\n# comment\n[a]: /fake\n```\n\n# Real\n\n[b]: /real\n" },
        { "tilde fence", "Intro.\n\n~~~\n\n# comment\n*[ABBR]: fake\n~~~\n\n# Real\n\n[b]: /real\n" },
        { "math block", "Intro.\n\n$$\n\n# x\n[^n]: fake\n$$\n\n# Real\n\n[b]: /real\n" },
        { "html comment", "Intro.\n\n<!--\n\n# hidden\n[a]: /fake\n-->\n\n# Real\n\n[b]: /real\n" },
        { "pre block", "Intro.\n\n<pre>\n\n# raw\n[a]: /fake\n</pre>\n\n# Real\n\n[b]: /real\n" },
        { "front matter", "---\ntitle: x\n\n# yaml comment\n[a]: /fake\n---\n\n# Real\n\n[b]: /real\n" },
        { "container", "Intro.\n\n::: note\n\n# Inside\n[a]: /inside\n:::\n\n# Real\n\n[b]: /real\n" },
        { "script block", "Intro.\n\n<script>\n\n# raw\n[a]: /fake\n</script>\n\n# Real\n\n[b]: /real\n" },
        { "paragraph run", "Intro.\n\n# Real\nText right below.\n[a]: /continues-the-paragraph\n\n[b]: /real\n" },
        { "indented code", "Intro.\n\n# Real\n\n    [a]: /indented-code\n\n[b]: /real\n" },
    };

    [Theory]
    [MemberData(nameof(SliceTraps))]
    public void SlicesStartingInsideABlock_FindWhatOneScanFinds(string trap, string markdown)
    {
        foreach (var ending in LineEndings)
        {
            var text = markdown.Replace("\n", ending);

            var sliced = MarkdownDefinitionCollector.Collect(text, TinySlice, ManySlices);

            Assert.True(MarkdownDefinitionCollector.Collect(text, WholeText, OneSlice).SequenceEqual(sliced), $"{trap}: slicing changed the definitions.");
            Assert.Contains("[b]: /real", sliced.Select(definition => definition.Text));
            Assert.DoesNotContain(sliced, definition => definition.Text.Contains("fake", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void DefinitionsInsideRawBlocks_AreNotCollected()
    {
        var text = "Intro.\n\n```\n[a]: /fenced\n```\n\n<div>\n[b]: /html\n</div>\n\n    [c]: /indented\n\n[d]: /real\n[^e]: Real note.\n*[HTML]: Real abbreviation\n";

        var definitions = MarkdownDefinitionCollector.Collect(text, TinySlice, ManySlices);

        Assert.Equal(["[d]: /real", "[^e]: Real note.", "*[HTML]: Real abbreviation"], definitions.Select(definition => definition.Text));
        Assert.Equal("e", definitions[1].FootnoteLabel);
        Assert.Equal(text.IndexOf("[d]", StringComparison.Ordinal), definitions[0].Offset);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RandomDocuments_FindWhatOneScanFinds(int lineEnding)
    {
        var random = new Random(FuzzSeed + lineEnding);
        var ending = LineEndings[lineEnding];
        for (var index = 0; index < FuzzDocuments; index++)
        {
            var builder = new StringBuilder();
            var lines = random.Next(MinFuzzLines, MaxFuzzLines);
            for (var line = 0; line < lines; line++)
            {
                builder.Append(FuzzLines[random.Next(FuzzLines.Length)]).Append(ending);
            }

            var text = builder.ToString();
            var expected = MarkdownDefinitionCollector.Collect(text, WholeText, OneSlice);
            Assert.True(expected.SequenceEqual(MarkdownDefinitionCollector.Collect(text, TinySlice, ManySlices)), $"Slicing changed the definitions of:\n{text}");
        }
    }

    [Fact]
    public void MoreDefinitionsThanShared_KeepsTheFirstOnes_AcrossSlices()
    {
        var text = Definitions("early", MaxDefinitions - 1) + "\n# Split\n\n" + Definitions("late", MaxDefinitions);

        var definitions = MarkdownDefinitionCollector.Collect(text, TinySlice, ManySlices);

        Assert.Equal(MaxDefinitions, definitions.Count);
        Assert.Equal("[late0]: /late0", definitions[^1].Text);
        Assert.True(MarkdownDefinitionCollector.Collect(text, WholeText, OneSlice).SequenceEqual(definitions));
    }

    [Fact]
    public void LongDefinitionsPastTheSharedOnes_DoNotEmptyTheResult()
    {
        var text = Definitions("short", MaxDefinitions) + "\n# Split\n\n" + LongDefinitions(LongDefinitionCount);

        var definitions = MarkdownDefinitionCollector.Collect(text, TinySlice, ManySlices);

        Assert.Equal(MaxDefinitions, definitions.Count);
        Assert.All(definitions, definition => Assert.StartsWith("[short", definition.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void DefinitionsAddingUpPastTheLimit_AreNotSharedAtAll()
    {
        var text = "Intro.\n\n# Split\n\n" + LongDefinitions(LongDefinitionCount) + "\n# Split again\n\n[after]: /after\n";

        Assert.Empty(MarkdownDefinitionCollector.Collect(text, TinySlice, ManySlices));
        Assert.Empty(MarkdownDefinitionCollector.Collect(text, WholeText, OneSlice));
    }

    private static string Definitions(string prefix, int count) =>
        string.Concat(Enumerable.Range(0, count).Select(index => $"[{prefix}{index}]: /{prefix}{index}\n"));

    private static string LongDefinitions(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(index => $"[long{index}]: /{new string('x', LongDefinitionChars)}\n"));
}
