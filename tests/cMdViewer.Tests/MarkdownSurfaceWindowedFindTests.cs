using System.IO;
using System.Text.Json;
using System.Windows.Media;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Find in a windowed document: the page highlights matches in the chunks it holds and reports exact counts, the host drives the rest.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceWindowedFindTests : IDisposable
{
    private const string DocumentFileName = "find.md";
    private const string Term = "zebra";
    private const string SpacedTerm = "Zebra   CROSSING";
    private const string BroadTerm = "e";
    private const int SmallBudgetChunks = 4;
    private const int AllChunksBudget = WindowedTestChunks.ChunkCount;
    private const int LoadedAtStart = 3;
    private const int InsideChunk = 1000;
    private const int FarChunk = 25;
    private const int OpenedLater = 12;
    private const int ActiveChunk = 1;
    private const int ActiveOrdinal = 4;
    private const int ActiveBlockOrdinal = 2;
    private const double FindBoxInset = 200;
    private const double CenterTolerance = 80;
    private const int MaxRangesPerChunk = 5000;
    private const string GreeterTerm = "Greeter";
    private const string GreeterMarkdown = "```csharp\npublic sealed class Greeter\n{\n    public string Greet(string name) => name;\n}\n```\n";

    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedFind").FullName;
    private readonly string documentPath;

    public MarkdownSurfaceWindowedFindTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
        documentPath = Path.Combine(folder, DocumentFileName);
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task Highlights_CoverEveryMatchOfTheLoadedChunks_AcrossInlineTagsLineBreaksAndBlocks_WithExactCounts() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = WindowedTestChunks.FindableHtml };
        await BeginLoadedAsync(host, AllChunksBudget);
        var generation = host.Surface.CurrentGeneration;

        host.Surface.HighlightFind(generation, Term, null, null);
        await host.WaitUntilAsync(() => CountsFor(host, Term).Count == LoadedAtStart, "a count for each loaded chunk");

        Assert.All(CountsFor(host, Term), count => Assert.Equal(WindowedTestChunks.ZebraMatches, count.Count));
        Assert.All(CountsFor(host, Term), count => Assert.Equal(generation, count.Generation));
        Assert.Equal([0, 1, 2], CountsFor(host, Term).Select(count => count.Chunk).Order());
        var texts = Strings(await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightTexts(MarkdownSurfaceWindowedScripts.AllHighlight)));
        Assert.Equal(LoadedAtStart * WindowedTestChunks.ZebraMatches, texts.Length);
        Assert.All(texts, text => Assert.Equal(Term, text.ToLowerInvariant()));
        Assert.Equal(0, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightCount(MarkdownSurfaceWindowedScripts.ActiveHighlight))).GetInt32());

        // A new term replaces the old one, case and runs of spaces do not matter, and a match may run over a block boundary.
        host.Surface.HighlightFind(generation, SpacedTerm, null, null);
        await host.WaitUntilAsync(() => CountsFor(host, SpacedTerm).Count == LoadedAtStart, "the counts of the second term");
        Assert.All(CountsFor(host, SpacedTerm), count => Assert.Equal(WindowedTestChunks.ZebraCrossingMatches, count.Count));
        var spaced = Strings(await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightTexts(MarkdownSurfaceWindowedScripts.AllHighlight)));
        Assert.Equal(LoadedAtStart * WindowedTestChunks.ZebraCrossingMatches, spaced.Length);
        Assert.All(spaced, text => Assert.Equal("zebracrossing", string.Concat(text.Where(character => !char.IsWhiteSpace(character))).ToLowerInvariant()));
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task TheActiveMatch_IsMarked_AndScrolledIntoViewAboveTheFindBox() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = WindowedTestChunks.FindableHtml };
        await BeginLoadedAsync(host, AllChunksBudget);
        host.Surface.BottomInset = FindBoxInset;
        await host.WaitUntilAsync("parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--bottom-inset')) > 0", "the inset to reach the page");

        // The match is in the second chunk, below the screen, and the window has to move to it.
        host.Surface.HighlightFind(host.Surface.CurrentGeneration, Term, ActiveChunk, ActiveOrdinal);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPainted, "the active match");
        await host.WaitUntilAsync(async () => await IsActiveMatchInPlaceAsync(host), "the active match to rest above the find box");

        var place = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPlace);
        Assert.Equal(Term, place.GetProperty("text").GetString());
        var center = (place.GetProperty("top").GetDouble() + place.GetProperty("bottom").GetDouble()) / 2;
        Assert.InRange(center, (place.GetProperty("available").GetDouble() / 2) - CenterTolerance, (place.GetProperty("available").GetDouble() / 2) + CenterTolerance);
        Assert.Equal(1, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightCount(MarkdownSurfaceWindowedScripts.ActiveHighlight))).GetInt32());

        // The ordinal counts in document order inside the chunk, so the fourth match here is the one that ends a block.
        host.Surface.HighlightFind(host.Surface.CurrentGeneration, Term, 0, ActiveBlockOrdinal);
        await host.WaitUntilAsync(async () => await IsActiveMatchInPlaceAsync(host), "the match of the first chunk");
        Assert.Equal(Term, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPlace)).GetProperty("text").GetString());
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task TheActiveMatch_InAnUnloadedChunk_LoadsThatChunkFirst() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = WindowedTestChunks.FindableHtml };
        await BeginLoadedAsync(host, AllChunksBudget);
        var requestsBefore = server.Batches.Count;

        host.Surface.HighlightFind(host.Surface.CurrentGeneration, Term, OpenedLater, ActiveBlockOrdinal);

        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPainted, "the active match in the far chunk");
        Assert.Equal(OpenedLater, server.Batches[requestsBefore][0]);
        await host.WaitUntilAsync(async () => await IsActiveMatchInPlaceAsync(host), "the match to be on screen");
        Assert.Contains(CountsFor(host, Term), count => count.Chunk == OpenedLater && count.Count == WindowedTestChunks.ZebraMatches);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task WhenAChunkIsDroppedAndLoadedAgain_ItsHighlightsAreDropped_AndPutBack() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = WindowedTestChunks.FindableHtml };
        await BeginLoadedAsync(host, SmallBudgetChunks);
        host.Surface.HighlightFind(host.Surface.CurrentGeneration, Term, null, null);
        await host.WaitUntilAsync(() => CountsFor(host, Term).Count == LoadedAtStart, "the counts of the first chunks");

        // Far away, the first chunks are gone, and so are their highlights; the ones now loaded have theirs.
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([FarChunk - 1, FarChunk, FarChunk + 1, FarChunk + 2]), "the chunks around the far place");
        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightCount(MarkdownSurfaceWindowedScripts.AllHighlight))).GetInt32() == SmallBudgetChunks * WindowedTestChunks.ZebraMatches,
            "highlights over exactly the loaded chunks");
        Assert.Equal(SmallBudgetChunks, CountsFor(host, Term).Select(count => count.Chunk).Count(chunk => chunk >= FarChunk - 1));

        var firstCounts = CountsFor(host, Term).Count(count => count.Chunk == 0);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(0, InsideChunk));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(0), "the first chunk again");
        await host.WaitUntilAsync(() => CountsFor(host, Term).Count(count => count.Chunk == 0) > firstCounts, "the first chunk to be counted again");
        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightCount(MarkdownSurfaceWindowedScripts.AllHighlight))).GetInt32() == SmallBudgetChunks * WindowedTestChunks.ZebraMatches,
            "highlights over the chunks loaded now");
    });

    [Fact]
    public Task ClearingTheFind_RemovesTheHighlights_AndLaterChunksAreNotHighlighted() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = WindowedTestChunks.FindableHtml };
        await BeginLoadedAsync(host, AllChunksBudget);
        var generation = host.Surface.CurrentGeneration;
        host.Surface.HighlightFind(generation, Term, ActiveChunk, ActiveOrdinal);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPainted, "the active match");

        host.Surface.ClearFindHighlight(generation);
        await host.WaitUntilAsync("!CSS.highlights.has('find-all') && !CSS.highlights.has('find-active')", "the highlights to go");
        var counted = host.ChunkFindCounts.Count;

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.WatchFrames);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.FramesWatched, "the page to settle after the find");
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(FarChunk), "a chunk to load after the find ended");
        await Task.Delay(Settle);
        Assert.Equal(counted, host.ChunkFindCounts.Count);
        Assert.False((await host.EvaluateAsync("CSS.highlights.has('find-all')")).GetBoolean());
    });

    [Fact]
    public Task ATermThatMatchesEverywhere_IsCountedInFull_ButPaintedOnlyUpToTheCap() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await BeginLoadedAsync(host, AllChunksBudget);

        host.Surface.HighlightFind(host.Surface.CurrentGeneration, BroadTerm, null, null);
        await host.WaitUntilAsync(() => CountsFor(host, BroadTerm).Count == LoadedAtStart, "the counts of the broad term");

        Assert.All(CountsFor(host, BroadTerm), count => Assert.True(count.Count > MaxRangesPerChunk, $"Chunk {count.Chunk} reported {count.Count}, which is capped."));
        Assert.Equal(LoadedAtStart * MaxRangesPerChunk, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightCount(MarkdownSurfaceWindowedScripts.AllHighlight))).GetInt32());
    });

    [Fact]
    public Task HighlightsOverCode_SurviveTheCodeBeingHighlightedBySyntax() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var code = string.Concat(new MarkdownDocumentRenderer().Render(GreeterMarkdown, CancellationToken.None).Select(section => section.Html));
        using var server = new WindowedChunkServer(host.Surface) { Render = index => WindowedTestChunks.Html(index, WindowedTestChunks.PartsPerChunk, index == 0 ? code : string.Empty) };
        await BeginLoadedAsync(host, AllChunksBudget);

        // Syntax highlighting rewrites the code's nodes, and the ranges over the old ones must be made again.
        host.Surface.HighlightFind(host.Surface.CurrentGeneration, GreeterTerm, null, null);
        await host.WaitUntilAsync("document.querySelector('.code-block code.hljs') !== null", "the code to be highlighted by syntax");
        await host.WaitUntilAsync(
            async () => Strings(await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.HighlightTexts(MarkdownSurfaceWindowedScripts.AllHighlight))) is [GreeterTerm],
            "the highlight to cover the rewritten code");
        Assert.True((await host.EvaluateAsync("[...CSS.highlights.get('find-all')].every(range => range.startContainer.isConnected)")).GetBoolean());
        Assert.Contains(CountsFor(host, GreeterTerm), count => count is { Chunk: 0, Count: 1 });
    });

    private async Task BeginLoadedAsync(MarkdownSurfaceTestHost host, int budgetChunks)
    {
        await host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, budgetChunks)).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([0, 1, 2]), "the first three chunks");
    }

    private static List<ChunkFindCount> CountsFor(MarkdownSurfaceTestHost host, string term) => [.. host.ChunkFindCounts.Where(count => count.Term == term)];

    private static async Task<bool> IsActiveMatchInPlaceAsync(MarkdownSurfaceTestHost host)
    {
        var place = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPlace);
        return place.ValueKind == JsonValueKind.Object && place.GetProperty("top").GetDouble() >= 0 && place.GetProperty("bottom").GetDouble() <= place.GetProperty("available").GetDouble();
    }

    private static string[] Strings(JsonElement element) => [.. element.EnumerateArray().Select(item => item.GetString() ?? string.Empty)];
}
