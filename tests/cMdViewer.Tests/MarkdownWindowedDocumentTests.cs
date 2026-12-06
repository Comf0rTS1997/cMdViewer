using System.Text;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using static cMdViewer.Tests.MarkdownWindowedDocumentCorpus;

namespace cMdViewer.Tests;

/// <summary>Differential tests: rendering a windowed document chunk by chunk, in any order, must give exactly what the full render gives.</summary>
public sealed class MarkdownWindowedDocumentTests
{
    private const int ShuffleSeed = 20261022;
    private const int FuzzSeed = 20261023;
    private const int FuzzDocuments = 400;
    private const int MinFuzzLines = 6;
    private const int MaxFuzzLines = 50;
    private const int TenChunks = 10;
    private const char BomCharacter = (char)0xFEFF;
    private const int MegabyteChars = 1024 * 1024;

    // Enough text for several default-size chunks and for the parallel definition scan, which only slices texts of two megabytes or more.
    private const int LargeDocumentChars = 2 * MegabyteChars + MegabyteChars / 4;
    private const int LargeDocumentSections = 50;
    private const int GiantChunkParagraphs = 200;
    private const int SmallTarget = 100;

    // Lines that open, close or fake the blocks a split must respect, plus headings, references and definitions.
    private static readonly string[] FuzzLines =
    [
        "# Heading", "## Heading", "# Heading", "para text", "para [ref] and [^n] and HTML", "", "", "   ", "Setext", "=====",
        "```", "```js", "~~~", "$$", "<!--", "-->", "<div>", "</div>", "<details>", "</details>", "<pre>", "</pre>",
        ":::", "::: note", "> quote", "> ## quoted heading", "    indented code", "---", "***", "| a | b |", "|---|---|", "| 1 | 2 |",
        "- item", "- ## item heading", "1. one", "  - nested", "[ref]: /ref \"Title\"", "[^n]: A note.", "*[HTML]: Hyper Text", "![img](a.png)", "Term", ":   Definition",
    ];

    public static TheoryData<string, int, int> CorpusCases
    {
        get
        {
            var cases = new TheoryData<string, int, int>();
            foreach (var name in DocumentNames)
            {
                for (var ending = 0; ending < LineEndings.Count; ending++)
                {
                    for (var setting = 0; setting < ChunkSettings.Count; setting++)
                    {
                        cases.Add(name, ending, setting);
                    }
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public async Task Corpus_RendersLikeTheFullRender_InOrderAndShuffled(string name, int ending, int setting)
    {
        var text = WithLineEnding(Documents[name], LineEndings[ending]);
        var (target, hard) = ChunkSettings[setting];

        await AssertMatchesFullRenderAsync(new MarkdownDocumentRenderer(target, hard), text, $"{name} / ending {ending} / setting {setting}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RandomDocuments_RenderLikeTheFullRender(int lineEnding)
    {
        var random = new Random(FuzzSeed + lineEnding);
        var ending = LineEndings[lineEnding];
        var (target, hard) = ChunkSettings[0];
        var renderer = new MarkdownDocumentRenderer(target, hard);
        for (var index = 0; index < FuzzDocuments; index++)
        {
            var builder = new StringBuilder("Intro").Append(ending).Append(ending);
            var lines = random.Next(MinFuzzLines, MaxFuzzLines);
            for (var line = 0; line < lines; line++)
            {
                builder.Append(FuzzLines[random.Next(FuzzLines.Length)]).Append(ending);
            }

            await AssertMatchesFullRenderAsync(renderer, builder.ToString(), $"random document:\n{builder}");
        }
    }

    [Fact]
    public async Task LargeDocument_AtTheRealChunkSize_RendersLikeTheFullRender()
    {
        var builder = new StringBuilder("Intro with a [reference][ref] and a note[^n].\n\n");
        var section = 0;
        while (builder.Length < LargeDocumentChars)
        {
            builder.Append(Sections(LargeDocumentSections)).Append("Again [reference][ref] and a note[^n].\n\n");
            section++;
        }

        builder.Append("[ref]: /ref\n[^n]: A note.\n");

        await AssertMatchesFullRenderAsync(new MarkdownDocumentRenderer(), builder.ToString(), $"large document of {section} blocks");
    }

    [Fact]
    public async Task Utf8BomFile_IsRenderedLikeItsBomlessText()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "cmdviewer-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var path = Path.Combine(directory, "bom.md");
            await File.WriteAllBytesAsync(path, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Documents["front matter"])]);

            var source = await new DocumentReader(Encoding.UTF8, int.MaxValue).ReadAsync(path, CancellationToken.None);

            Assert.NotEqual(BomCharacter, source.Text[0]);
            var (target, hard) = ChunkSettings[1];
            await AssertMatchesFullRenderAsync(new MarkdownDocumentRenderer(target, hard), source.Text, "BOM file");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void ChunkTable_MatchesTheChunksOfTheFullRender(string name, int ending, int setting)
    {
        var text = WithLineEnding(Documents[name], LineEndings[ending]);
        var (target, hard) = ChunkSettings[setting];

        var document = new MarkdownDocumentRenderer(target, hard).OpenWindowed(text, CancellationToken.None);
        var chunks = MarkdownChunker.Split(text, target, hard).ToList();

        Assert.Equal(chunks.Count, document.ChunkCount);
        Assert.Equal(text.Length, document.TextLength);
        for (var index = 0; index < chunks.Count; index++)
        {
            Assert.Equal(chunks[index].StartOffset, document.ChunkStartOffset(index));
            Assert.Equal(chunks[index].EndOffset - chunks[index].StartOffset, document.ChunkChars(index));
        }

        Assert.Equal(Enumerable.Range(0, chunks.Count).Select(document.ChunkChars), document.ChunkCharCounts);
        Assert.Equal(text.Length, document.ChunkCharCounts.Sum());
    }

    [Fact]
    public void ChunkTable_OfTenChunks_CoversTheTextWithoutGaps()
    {
        var text = string.Concat(Enumerable.Range(0, TenChunks).Select(index => $"# Part {index}\n\n{new string('x', SmallTarget)}\n\n"));

        var document = new MarkdownDocumentRenderer(SmallTarget, int.MaxValue).OpenWindowed(text, CancellationToken.None);

        Assert.Equal(TenChunks, document.ChunkCount);
        Assert.Equal(0, document.ChunkStartOffset(0));
        for (var index = 1; index < document.ChunkCount; index++)
        {
            Assert.Equal(document.ChunkStartOffset(index - 1) + document.ChunkChars(index - 1), document.ChunkStartOffset(index));
        }

        Assert.Equal(text.Length, document.ChunkStartOffset(document.ChunkCount - 1) + document.ChunkChars(document.ChunkCount - 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("# Only a heading")]
    [InlineData("just text, no heading, no newline")]
    public async Task EmptyAndTinyDocuments_RenderLikeTheFullRender(string text)
    {
        var (target, hard) = ChunkSettings[0];
        var renderer = new MarkdownDocumentRenderer(target, hard);

        await AssertMatchesFullRenderAsync(renderer, text, $"tiny document '{text}'");
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        Assert.Equal(1, document.ChunkCount);
        Assert.Equal(text.Length, document.ChunkChars(0));
    }

    [Fact]
    public async Task DocumentWithoutSplitPoints_IsOneGiantChunk()
    {
        var text = string.Concat(Enumerable.Repeat("A paragraph that goes on and on without any heading to split at.\n\n", GiantChunkParagraphs));
        var renderer = new MarkdownDocumentRenderer(SmallTarget, int.MaxValue);

        var document = renderer.OpenWindowed(text, CancellationToken.None);

        Assert.True(text.Length > SmallTarget);
        Assert.Equal(1, document.ChunkCount);
        Assert.Equal(text.Length, document.ChunkChars(0));
        await AssertMatchesFullRenderAsync(renderer, text, "giant chunk");
    }

    [Fact]
    public async Task ChunkIndexes_OutOfRange_Throw()
    {
        var document = new MarkdownDocumentRenderer().OpenWindowed("# Heading\n", CancellationToken.None);

        Assert.Throws<ArgumentOutOfRangeException>(() => document.ChunkChars(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ChunkStartOffset(document.ChunkCount));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await document.RenderChunkAsync(document.ChunkCount, CancellationToken.None));
    }

    [Fact]
    public void OpenWindowed_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => new MarkdownDocumentRenderer().OpenWindowed("# Heading\n", cts.Token));
    }

    [Fact]
    public void Limits_AreFiftyMegabytes()
    {
        Assert.Equal(50 * MegabyteChars, WindowedDocumentLimits.ThresholdChars);
        Assert.Equal(50 * MegabyteChars, WindowedDocumentLimits.LiveBudgetChars);
    }

    private static async Task AssertMatchesFullRenderAsync(MarkdownDocumentRenderer renderer, string text, string label)
    {
        var full = Full(renderer, text);
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        var batches = await ReadIndexAsync(document);

        Assert.Equal(Enumerable.Range(0, document.ChunkCount), batches.Select(batch => batch.ChunkIndex));
        Assert.True(full.Headings.SequenceEqual(batches.SelectMany(batch => batch.Headings)), $"{label}: the pass headings differ from the full render's.");

        var inOrder = await RenderAsync(document, Enumerable.Range(0, document.ChunkCount));
        AssertSameAsFull(full, inOrder, $"{label} (in order)");

        AssertSameAsFull(full, await RenderAsync(document, Enumerable.Range(0, document.ChunkCount).Reverse()), $"{label} (reversed)");
        AssertSameAsFull(full, await RenderAsync(document, Shuffled(document.ChunkCount)), $"{label} (shuffled)");

        var first = document.RenderFirstChunk(CancellationToken.None);
        Assert.Equal(inOrder[0].Html, first.Html);
        Assert.True(inOrder[0].Headings.SequenceEqual(first.Headings), $"{label}: the first chunk differs.");
    }

    private static void AssertSameAsFull(FullRender full, MarkdownWindowedChunk[] chunks, string label)
    {
        Assert.True(full.Html == string.Concat(chunks.Select(chunk => chunk.Html)), $"{label}: the HTML differs from the full render's.");
        Assert.True(full.Headings.SequenceEqual(chunks.SelectMany(chunk => chunk.Headings)), $"{label}: the headings differ from the full render's.");
    }

    private static int[] Shuffled(int count)
    {
        var order = Enumerable.Range(0, count).ToArray();
        new Random(ShuffleSeed + count).Shuffle(order);
        return order;
    }
}
