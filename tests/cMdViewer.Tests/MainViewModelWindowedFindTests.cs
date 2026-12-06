using System.Globalization;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;
using static cMdViewer.Tests.WindowedViewModelWaits;

namespace cMdViewer.Tests;

/// <summary>Find in a windowed document runs over its whole index and drives the page's highlighting, instead of the page's own find.</summary>
[Collection(WpfCollection.Name)]
public sealed class MainViewModelWindowedFindTests : IDisposable
{
    private const string Term = WindowedViewModelDocument.Term;
    private const string AnchorHeading = "section-60";
    private const string NoResults = "No results";
    private const int LongDebounceMilliseconds = 400;
    private const int TypingDebounceMilliseconds = 300;
    private const int SettleMilliseconds = 800;

    private readonly WpfAppFixture wpf;

    public MainViewModelWindowedFindTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
    }

    [Fact]
    public Task ATermTypedWhileIndexing_IsQueuedWithTheIndexProgress_ThenRunsWhenTheIndexIsComplete() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var result = await SearchReferenceAsync(text, Term);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;
        var open = harness.ViewModel.OpenPathAsync(harness.Harness.WriteFile("big.md", text));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1);

        harness.ViewModel.IsFindOpen = true;
        harness.ViewModel.FindText = Term;
        await WaitUntilAsync(() => harness.ViewModel.FindStatus == "Indexing… 0%");

        Assert.Empty(harness.Surface.FindHighlights);

        pageReady.SetResult();
        await open;
        await WaitUntilAsync(() => harness.Surface.FindHighlights.Count == 1);

        Assert.Equal(new SurfaceFindHighlight(harness.Surface.CurrentGeneration, Term, 0, 0), harness.Surface.FindHighlights[0]);
        Assert.Equal(Active(1, result.Total), harness.ViewModel.FindStatus);
        Assert.Empty(harness.Surface.FindTerms);
        Assert.Equal(0, harness.Surface.StopFindCount);
    });

    [Fact]
    public Task FindNextAndPrevious_VisitEveryMatchOfTheWholeDocument_AndWrapAround() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var result = await SearchReferenceAsync(text, Term);
        Assert.Equal(WindowedViewModelDocument.CountOccurrences(text, Term), result.Total);
        await harness.OpenAndIndexAsync(text);
        await StartFindAsync(harness, Term);
        var generation = harness.Surface.CurrentGeneration;

        for (var match = 1; match < result.Total; match++)
        {
            harness.ViewModel.FindNextCommand.Execute(null);

            var (chunk, ordinal) = result.Locate(match);
            Assert.Equal(new SurfaceFindHighlight(generation, Term, chunk, ordinal), harness.Surface.FindHighlights[^1]);
            Assert.Equal(Active(match + 1, result.Total), harness.ViewModel.FindStatus);
        }

        harness.ViewModel.FindNextCommand.Execute(null);

        Assert.Equal(new SurfaceFindHighlight(generation, Term, 0, 0), harness.Surface.FindHighlights[^1]);
        Assert.Equal(Active(1, result.Total), harness.ViewModel.FindStatus);

        harness.ViewModel.FindPreviousCommand.Execute(null);

        var (lastChunk, lastOrdinal) = result.Locate(result.Total - 1);
        Assert.Equal(new SurfaceFindHighlight(generation, Term, lastChunk, lastOrdinal), harness.Surface.FindHighlights[^1]);
        Assert.Equal(Active(result.Total, result.Total), harness.ViewModel.FindStatus);
        Assert.Equal(0, harness.Surface.FindNextCount);
    });

    [Fact]
    public Task TheFirstMatch_IsTheOneInTheChunkOfTheHeadingTheReaderIsAt() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        var result = await reference.SearchAsync(Term);
        await harness.OpenAndIndexAsync(text);
        harness.Surface.RaiseActiveHeading(AnchorHeading);
        var readerChunk = reference.ChunkOf(AnchorHeading);
        Assert.True(result.ChunkCounts[readerChunk] > 0);

        await StartFindAsync(harness, Term);

        Assert.Equal(new SurfaceFindHighlight(harness.Surface.CurrentGeneration, Term, readerChunk, 0), harness.Surface.FindHighlights[0]);
        Assert.Equal(Active(result.ChunkCounts.Take(readerChunk).Sum() + 1, result.Total), harness.ViewModel.FindStatus);
    });

    [Fact]
    public Task ATermWithoutMatches_SaysSo_AndHighlightsNothingActive() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));

        await StartFindAsync(harness, "qqqqq");

        Assert.Equal(new SurfaceFindHighlight(harness.Surface.CurrentGeneration, "qqqqq", null, null), harness.Surface.FindHighlights[0]);
        Assert.Equal(NoResults, harness.ViewModel.FindStatus);
        harness.ViewModel.FindNextCommand.Execute(null);
        Assert.Single(harness.Surface.FindHighlights);
    });

    [Fact]
    public Task TheTerm_IsMatchedWithItsWhitespaceCollapsed_AndTrimmed() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        await harness.OpenAndIndexAsync(text);

        await StartFindAsync(harness, "  zebra \t crossing ");

        var crossings = WindowedViewModelDocument.CountOccurrences(text, "zebra crossing");
        Assert.Equal("zebra crossing", harness.Surface.FindHighlights[0].Term);
        Assert.Equal(Active(1, crossings), harness.ViewModel.FindStatus);
    });

    [Fact]
    public Task TheExactCountsOfThePage_ReplaceTheIndexCounts_KeepingTheActiveMatch() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var result = await SearchReferenceAsync(text, Term);
        await harness.OpenAndIndexAsync(text);
        await StartFindAsync(harness, Term);
        var generation = harness.Surface.CurrentGeneration;
        const int Chunk = 3;

        harness.Surface.RaiseChunkFindCount(new ChunkFindCount(generation, Chunk, Term, result.ChunkCounts[Chunk] + 2));
        Assert.Equal(Active(1, result.Total + 2), harness.ViewModel.FindStatus);

        harness.Surface.RaiseChunkFindCount(new ChunkFindCount(generation, Chunk, Term, result.ChunkCounts[Chunk] + 5));
        Assert.Equal(Active(1, result.Total + 5), harness.ViewModel.FindStatus);

        harness.Surface.RaiseChunkFindCount(new ChunkFindCount(generation, Chunk, "other", 1));
        harness.Surface.RaiseChunkFindCount(new ChunkFindCount(generation + 1, Chunk, Term, 1));
        harness.Surface.RaiseChunkFindCount(new ChunkFindCount(generation, Chunk, Term, result.ChunkCounts[Chunk] + 5));
        Assert.Equal(Active(1, result.Total + 5), harness.ViewModel.FindStatus);

        // A chunk before the active one changes the numbering, not the match the reader is at.
        harness.ViewModel.FindNextCommand.Execute(null);
        harness.Surface.RaiseChunkFindCount(new ChunkFindCount(generation, 0, Term, result.ChunkCounts[0] + 1));
        Assert.Equal(Active(2, result.Total + 6), harness.ViewModel.FindStatus);
        Assert.Equal(new SurfaceFindHighlight(generation, Term, 0, 1), harness.Surface.FindHighlights[^1]);
    });

    [Fact]
    public Task ClosingFind_ClearsTheHighlights_AndCancelsASearchStillWaitingToRun() => wpf.RunAsync(async () =>
    {
        var policy = WindowedViewModelDocument.Policy(TimeSpan.FromMilliseconds(LongDebounceMilliseconds));
        using var harness = new WindowedViewModelHarness(policy);
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        harness.ViewModel.IsFindOpen = true;

        harness.ViewModel.FindText = Term;
        harness.ViewModel.IsFindOpen = false;
        await Task.Delay(TimeSpan.FromMilliseconds(SettleMilliseconds));

        Assert.Empty(harness.Surface.FindHighlights);
        Assert.Equal(new[] { harness.Surface.CurrentGeneration }, harness.Surface.FindClears);
        Assert.Equal(string.Empty, harness.ViewModel.FindStatus);
        Assert.Equal(Term, harness.ViewModel.FindText);
        Assert.Equal(0, harness.Surface.StopFindCount);
    });

    [Fact]
    public Task ClosingFindAfterResults_ClearsThemAndReopeningSearchesTheKeptText() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var result = await SearchReferenceAsync(text, Term);
        await harness.OpenAndIndexAsync(text);
        await StartFindAsync(harness, Term);

        harness.ViewModel.IsFindOpen = false;

        Assert.Equal(new[] { harness.Surface.CurrentGeneration }, harness.Surface.FindClears);
        Assert.Equal(string.Empty, harness.ViewModel.FindStatus);

        harness.ViewModel.IsFindOpen = true;
        await WaitUntilAsync(() => harness.Surface.FindHighlights.Count == 2);

        Assert.Equal(Active(1, result.Total), harness.ViewModel.FindStatus);
        Assert.Equal(Term, harness.ViewModel.FindText);
    });

    [Fact]
    public Task AnEmptyOrBlankTerm_ClearsEverything() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        await StartFindAsync(harness, Term);

        harness.ViewModel.FindText = string.Empty;
        await WaitUntilAsync(() => harness.Surface.FindClears.Count == 1);

        Assert.Equal(string.Empty, harness.ViewModel.FindStatus);

        await StartFindAsync(harness, Term);
        harness.ViewModel.FindText = "   ";
        await WaitUntilAsync(() => harness.Surface.FindClears.Count == 2);

        Assert.Equal(string.Empty, harness.ViewModel.FindStatus);
        Assert.Equal(2, harness.Surface.FindHighlights.Count);
    });

    [Fact]
    public Task Typing_RunsOnlyTheLastTerm_OnceThePauseHasPassed() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.FromMilliseconds(TypingDebounceMilliseconds)));
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        harness.ViewModel.IsFindOpen = true;

        foreach (var typed in new[] { "z", "ze", "zeb", "zebr", Term })
        {
            harness.ViewModel.FindText = typed;
        }

        await WaitUntilAsync(() => harness.Surface.FindHighlights.Count >= 1);
        await Task.Delay(TimeSpan.FromMilliseconds(SettleMilliseconds));

        Assert.Equal(Term, Assert.Single(harness.Surface.FindHighlights).Term);
    });

    [Fact]
    public Task AReloadedDocument_IsSearchedAgainForTheTermStillInTheBox() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var result = await SearchReferenceAsync(text, Term);
        await harness.OpenAndIndexAsync(text);
        await StartFindAsync(harness, Term);

        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => harness.Surface.FindHighlights.Count == 2);

        Assert.Equal(new SurfaceFindHighlight(harness.Surface.CurrentGeneration, Term, 0, 0), harness.Surface.FindHighlights[1]);
        Assert.Equal(Active(1, result.Total), harness.ViewModel.FindStatus);
    });

    [Fact]
    public Task AClassicDocument_KeepsUsingThePagesOwnFind() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        await harness.ViewModel.OpenPathAsync(harness.WriteDocument("small.md", WindowedViewModelDocument.SmallSectionCount));
        harness.ViewModel.IsFindOpen = true;

        harness.ViewModel.FindText = Term;
        harness.ViewModel.FindNextCommand.Execute(null);
        harness.ViewModel.IsFindOpen = false;

        Assert.Equal(new[] { Term }, harness.Surface.FindTerms);
        Assert.Equal(1, harness.Surface.FindNextCount);
        Assert.Equal(1, harness.Surface.StopFindCount);
        Assert.Empty(harness.Surface.FindHighlights);
        Assert.Empty(harness.Surface.FindClears);
    });

    private static string Active(int number, int total) => string.Format(CultureInfo.CurrentCulture, "{0:N0} of {1:N0}", number, total);

    private static async Task<MarkdownWindowedSearchResult> SearchReferenceAsync(string text, string term) =>
        await (await WindowedViewModelReference.CreateAsync(text)).SearchAsync(term);

    private static async Task StartFindAsync(WindowedViewModelHarness harness, string term)
    {
        var before = harness.Surface.FindHighlights.Count;
        harness.ViewModel.IsFindOpen = true;
        harness.ViewModel.FindText = term;
        await WaitUntilAsync(() => harness.Surface.FindHighlights.Count == before + 1);
    }
}
