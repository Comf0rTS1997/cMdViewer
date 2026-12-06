using cMdViewer.Core.Rendering;
using static cMdViewer.Tests.MarkdownWindowedDocumentCorpus;

namespace cMdViewer.Tests;

/// <summary>Searching counts a term over the text of the whole document, and every match can be placed in its chunk.</summary>
public sealed class MarkdownWindowedSearchTests
{
    private const int SplitAtEveryHeading = 1;
    private const int Sections = 300;
    private const int ManyChunks = 6000;
    private const int ConcurrentSearches = 12;
    private const int LargeChunkCharacter = 0xC4;
    private const int SecondUmlaut = 0xD6;

    private static readonly MarkdownDocumentRenderer Renderer = new(SplitAtEveryHeading, int.MaxValue);

    private static readonly string Needles = string.Concat(Enumerable.Range(0, Sections).Select(index =>
        $"# Section {index}\n\nThe needle appears here and NEEDLE there; haystack {index}.\n\n"));

    [Fact]
    public async Task Search_CountsCaseInsensitively_InEveryChunk()
    {
        var document = await IndexedAsync(Needles);

        var result = await document.SearchAsync("needle", CancellationToken.None);

        Assert.Equal(Sections * 2, result.Total);
        Assert.All(result.ChunkCounts, count => Assert.Equal(2, count));
        Assert.Equal(Sections, (await document.SearchAsync("SECTION", CancellationToken.None)).Total);
        Assert.Equal(0, (await document.SearchAsync("absent", CancellationToken.None)).Total);
    }

    [Theory]
    [InlineData("duplicate headings", "topic")]
    [InlineData("duplicate headings", "t")]
    [InlineData("duplicate headings", "p")]
    [InlineData("mixed blocks", "e")]
    [InlineData("mixed blocks", "the ")]
    [InlineData("mixed blocks", "heading")]
    [InlineData("footnotes", "note")]
    [InlineData("footnotes", "Text1")]
    [InlineData("definitions at the end", "docs")]
    [InlineData("inline heading text", "heading")]
    [InlineData("html blocks", "inside")]
    public async Task Search_AgreesWithANaiveCount_OfTheIndexedText(string name, string term)
    {
        var document = await IndexedAsync(Documents[name]);

        var result = await document.SearchAsync(term, CancellationToken.None);

        Assert.Equal(Enumerable.Range(0, document.ChunkCount).Select(chunk => NaiveCount(TextOf(document, chunk), term)), result.ChunkCounts);
        Assert.Equal(result.ChunkCounts.Sum(), result.Total);
        Assert.True(result.Total > 0, $"The term '{term}' was meant to occur in '{name}'.");
    }

    [Fact]
    public async Task Search_MatchesAcrossInlineElements_AndBlockBoundaries_AfterNormalisingWhitespace()
    {
        var document = await IndexedAsync("A *big* and **bold** `code` word.\n\nSecond paragraph\nwraps here.\n\n- item\n- another");

        Assert.Equal(1, (await document.SearchAsync("big and bold code word", CancellationToken.None)).Total);
        Assert.Equal(1, (await document.SearchAsync("word. second paragraph wraps", CancellationToken.None)).Total);
        Assert.Equal(1, (await document.SearchAsync("  PARAGRAPH \t\n WRAPS  ", CancellationToken.None)).Total);
        Assert.Equal(1, (await document.SearchAsync("item another", CancellationToken.None)).Total);
        Assert.Equal(0, (await document.SearchAsync("bigand", CancellationToken.None)).Total);
    }

    [Fact]
    public async Task Search_NormalisesTheTerm_AndTreatsABlankOneAsNothing()
    {
        var document = await IndexedAsync("some text here");

        var spaced = await document.SearchAsync("  some \t\n text  ", CancellationToken.None);
        var blank = await document.SearchAsync(" \t\n ", CancellationToken.None);

        Assert.Equal("some text", spaced.Term);
        Assert.Equal(1, spaced.Total);
        Assert.Equal(string.Empty, blank.Term);
        Assert.Equal(0, blank.Total);
        Assert.Throws<ArgumentOutOfRangeException>(() => blank.Locate(0));
    }

    [Fact]
    public async Task Search_NeverCountsOverlappingMatches()
    {
        var document = await IndexedAsync("aaaaa and abab abab ababab");

        Assert.Equal(2, (await document.SearchAsync("aa", CancellationToken.None)).Total);
        Assert.Equal(3, (await document.SearchAsync("abab", CancellationToken.None)).Total);
    }

    [Fact]
    public async Task Search_IgnoresCase_OfNonAsciiLetters()
    {
        var upper = new string([(char)LargeChunkCharacter, (char)SecondUmlaut]);
        var document = await IndexedAsync("Word " + upper + " and " + upper.ToLowerInvariant() + " end");

        Assert.Equal(2, (await document.SearchAsync(upper, CancellationToken.None)).Total);
        Assert.Equal(2, (await document.SearchAsync(upper.ToLowerInvariant(), CancellationToken.None)).Total);
    }

    [Fact]
    public async Task Locate_PlacesEveryMatch_AndMatchesTheChunkCounts()
    {
        var document = await IndexedAsync(Needles + "# Tail\n\nno matches here\n");
        var result = await document.SearchAsync("needle", CancellationToken.None);

        var expected = result.ChunkCounts.SelectMany((count, chunk) => Enumerable.Range(0, count).Select(ordinal => (chunk, ordinal))).ToList();

        Assert.Equal(result.Total, expected.Count);
        for (var global = 0; global < result.Total; global++)
        {
            Assert.Equal(expected[global], result.Locate(global));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => result.Locate(result.Total));
        Assert.Throws<ArgumentOutOfRangeException>(() => result.Locate(-1));
    }

    [Fact]
    public async Task Locate_SkipsChunksWithoutMatches()
    {
        var document = await IndexedAsync("# A\n\nhit\n\n# B\n\nnothing\n\n# C\n\nnothing\n\n# D\n\nhit hit\n");

        var result = await document.SearchAsync("hit", CancellationToken.None);

        Assert.Equal([1, 0, 0, 2], result.ChunkCounts);
        Assert.Equal((0, 0), result.Locate(0));
        Assert.Equal((3, 0), result.Locate(1));
        Assert.Equal((3, 1), result.Locate(2));
    }

    [Fact]
    public async Task WithChunkCount_ReplacesOneCount_AndShiftsEverythingAfterIt()
    {
        var document = await IndexedAsync("# A\n\nhit\n\n# B\n\nhit hit\n\n# C\n\nhit\n");
        var estimate = await document.SearchAsync("hit", CancellationToken.None);

        var exact = estimate.WithChunkCount(1, 5).WithChunkCount(0, 0);

        Assert.Equal([1, 2, 1], estimate.ChunkCounts);
        Assert.Equal([0, 5, 1], exact.ChunkCounts);
        Assert.Equal(6, exact.Total);
        Assert.Equal((1, 4), exact.Locate(4));
        Assert.Equal((2, 0), exact.Locate(5));
        Assert.Equal(estimate.Term, exact.Term);
        Assert.Throws<ArgumentOutOfRangeException>(() => estimate.WithChunkCount(3, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => estimate.WithChunkCount(0, -1));
    }

    [Fact]
    public async Task Search_BeforeAPassWasStarted_Throws()
    {
        var document = Renderer.OpenWindowed(Needles, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => document.SearchAsync("needle", CancellationToken.None));
    }

    [Fact]
    public async Task Search_WhileThePassRuns_WaitsForTheWholeIndex()
    {
        var document = Renderer.OpenWindowed(Needles, CancellationToken.None);
        await using var pass = document.StartIndexPass(CancellationToken.None);

        var result = await document.SearchAsync("needle", CancellationToken.None);

        Assert.Equal(document.ChunkCount, document.PublishedChunkCount);
        Assert.Equal(Sections * 2, result.Total);
    }

    [Fact]
    public async Task Search_AfterThePassWasStopped_ThrowsTheCancellation()
    {
        var document = Renderer.OpenWindowed(string.Concat(Enumerable.Range(0, ManyChunks).Select(index => $"# Heading {index}\n\ntext\n\n")), CancellationToken.None);
        var pass = document.StartIndexPass(CancellationToken.None);
        await pass.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => document.SearchAsync("text", CancellationToken.None));
    }

    [Fact]
    public async Task Search_WithACancelledToken_Throws()
    {
        var document = await IndexedAsync(Needles);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => document.SearchAsync("needle", cts.Token));
    }

    [Fact]
    public async Task NewSearch_CancelsTheOneStillWaitingForTheIndex()
    {
        var document = Renderer.OpenWindowed(string.Concat(Enumerable.Range(0, ManyChunks).Select(index => $"# Heading {index}\n\nneedle {index}\n\n")), CancellationToken.None);
        await using var pass = document.StartIndexPass(1, CancellationToken.None);

        var first = document.SearchAsync("needle", CancellationToken.None);
        var second = document.SearchAsync("heading", CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var result = await second;
        Assert.Equal(ManyChunks, result.Total);
    }

    [Fact]
    public async Task ConcurrentSearches_OnlyTheLatestIsGuaranteed_AndEveryResultIsRight()
    {
        var document = await IndexedAsync(Needles);
        var terms = Enumerable.Range(0, ConcurrentSearches).Select(index => index % 2 == 0 ? "needle" : "haystack").ToList();

        var searches = terms.Select(term => document.SearchAsync(term, CancellationToken.None)).ToList();
        var outcomes = await Task.WhenAll(searches.Select(Settle));

        Assert.NotNull(outcomes[^1]);
        for (var index = 0; index < outcomes.Length; index++)
        {
            if (outcomes[index] is { } result)
            {
                Assert.Equal(terms[index] == "needle" ? Sections * 2 : Sections, result.Total);
            }
        }
    }

    [Fact]
    public async Task Search_RunsOnSeveralDocumentsAtOnce()
    {
        var documents = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => IndexedAsync(Needles)));

        var results = await Task.WhenAll(documents.Select(document => document.SearchAsync("needle", CancellationToken.None)));

        Assert.All(results, result => Assert.Equal(Sections * 2, result.Total));
    }

    [Fact]
    public async Task Search_Rejects_ANullTerm()
    {
        var document = await IndexedAsync(Needles);

        await Assert.ThrowsAsync<ArgumentNullException>(() => document.SearchAsync(null!, CancellationToken.None));
    }

    private static async Task<MarkdownWindowedDocument> IndexedAsync(string text)
    {
        var document = Renderer.OpenWindowed(text, CancellationToken.None);
        await ReadIndexAsync(document);
        return document;
    }

    private static async Task<MarkdownWindowedSearchResult?> Settle(Task<MarkdownWindowedSearchResult> search)
    {
        try
        {
            return await search;
        }
        catch (OperationCanceledException)
        {
            // A newer search took over, which is the behaviour under test.
            return null;
        }
    }

    private static string TextOf(MarkdownWindowedDocument document, int chunk)
    {
        var scan = document.Scan(chunk, CancellationToken.None);
        return scan.Text.Read(new char[scan.Text.CharCount]).ToString();
    }

    private static int NaiveCount(string text, string term)
    {
        var normalized = string.Join(' ', term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var count = 0;
        for (var index = text.IndexOf(normalized, StringComparison.OrdinalIgnoreCase); index >= 0; index = text.IndexOf(normalized, index + normalized.Length, StringComparison.OrdinalIgnoreCase))
        {
            count++;
        }

        return count;
    }
}
