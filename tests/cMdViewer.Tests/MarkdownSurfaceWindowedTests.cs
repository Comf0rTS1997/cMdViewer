using System.IO;
using System.Text.Json;
using System.Windows.Media;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>A windowed document in the live page: placeholders, requests, scroll stability and the budget, served with synthetic chunks.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceWindowedTests : IDisposable
{
    private const string DocumentFileName = "windowed.md";
    private const int AllChunksBudget = WindowedTestChunks.ChunkCount;
    private const int SmallBudgetChunks = 4;
    private const double MinEstimatedPxPerChar = 0.3;
    private const double MaxEstimatedPxPerChar = 0.6;
    private const double HeightTolerance = 1;
    private const double AverageTolerance = 0.04;
    private const double StableTolerance = 1.5;
    // The page's scroll padding plus a heading's own scroll margin, both 16px.
    private const double HeadingRestOffset = 32;
    private const double InsideChunk = 1000;
    private const double HeadingOffset = 100;
    private const double HeadingAboveViewport = -5000;
    private const double ShiftedByEstimate = 1000;
    private const int OpenChunk = 20;
    private const int FarChunk = 25;
    private const int FarthestChunk = 30;
    private const int HeadingPart = 100;
    private const int HugeChunkCount = 400;
    private const int HugeChunkChars = 256 * 1024;

    // Chrome lays out in 1/64 px units that run out at 2^25 pixels; the page keeps its document below this.
    private const double LayoutLimitPixels = 33_554_432;
    private const int GrownPart = 10;
    private const int GrownHeight = 1500;
    private const int StaleChunk = 1;

    // Chunks the second document never asks for, so nothing legitimate could have put the marker there.
    private const int HostStaleChunk = 8;
    private const int PageStaleChunk = 7;
    private const int SecondDocumentChunks = 10;
    private const string StaleMarker = "stale-chunk-marker";
    private const double SpyOffset = 10;
    private const double ReloadedOffset = 200;
    private const double ZoomFactor = 1.5;
    private const int MeasuredChunk = 0;
    private const int UnmeasuredChunk = 10;

    // 1.5x zoom narrows the 804px column to about 630px, which wraps one more line into most paragraphs.
    private const double MinZoomGrowth = 1.05;
    private const double MaxZoomGrowth = 1.6;

    // The page keeps the placeholders as they are until the measured average moves by 3%, so they may trail a measured chunk by that much.
    private const double PlaceholderTolerance = 0.03;
    private const string ClassicFileName = "classic.md";
    private const string ClassicTitle = "Classic title";

    // Enough text that the second heading can be scrolled to the top.
    private static readonly string ClassicFiller = string.Concat(Enumerable.Repeat("A paragraph of filler text for the classic document.\n\n", 80));
    private const string CollectGarbageMethod = "HeapProfiler.collectGarbage";
    private const string EmptyParameters = "{}";
    private const string DisableAnchoring = "document.documentElement.style.overflowAnchor = 'none'; true";

    // Far enough below the top of the chunk to start outside the page's preload margin.
    private const int BlockPart = 40;
    private const int LazyDiagrams = 3;
    private const int LazyMath = 2;
    private const string LeakCodeId = "leak-code";
    private const string LeakBlock = $"<div class=\"code-block\"><pre><code id=\"{LeakCodeId}\" class=\"language-csharp\">public sealed class Leaked {{ }}</code></pre></div>";

    private const string LazyBlocksMarkdown = """
        ```mermaid
        graph TD
            A[Start] --> B[Done]
        ```

        ```dot
        digraph G { first -> second; }
        ```

        Inline math $a^2 + b^2 = c^2$ and a block:

        $$
        \int_0^1 x \, dx
        $$

        ```csharp
        public sealed class Printed { }
        ```

        ```mermaid
        graph LR
            C[Second] --> D[Diagram]
        ```
        """;

    // Long enough for the page's visibility report and the debounce behind it to have run.
    private static readonly TimeSpan RequestSettle = TimeSpan.FromMilliseconds(400);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowed").FullName;
    private readonly string documentPath;

    public MarkdownSurfaceWindowedTests(WpfAppFixture wpf)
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
    public Task ADocumentTallerThanTheLayoutLimit_IsCompressedToFit_SoItsEndIsStillReachable() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };

        // A hundred megabytes of text takes about 46 million pixels at the default estimate, which is more than a page can be.
        var layout = new WindowedDocumentLayout([.. Enumerable.Repeat(HugeChunkChars, HugeChunkCount)], 50 * 1024 * 1024, null, null);
        var begin = host.BeginWindowedAsync(documentPath, false, layout);
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first request");
        await host.EvaluateAsync("scrollTo(0, 1e9); true");
        await host.WaitUntilAsync(() => server.Requested.Contains(HugeChunkCount - 1), "the page to ask for the last chunk");

        var facts = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts);
        var heights = Doubles(facts, "heights");
        Assert.InRange(heights.Sum(), 1, LayoutLimitPixels);
        Assert.InRange(facts.GetProperty("documentHeight").GetDouble(), 1, LayoutLimitPixels);

        // The last chunks sit one below the other, not stacked on the limit, and the window shows the end of the document.
        var tops = Doubles(await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkTops), "tops");
        Assert.All(tops.Skip(HugeChunkCount - 5).Zip(tops.Skip(HugeChunkCount - 6)), pair => Assert.True(pair.First - pair.Second > 100, "Chunks near the end are stacked on each other."));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.AtEndOfDocument, "the window to rest at the end of the document");

        server.HoldAll = false;
        server.ReleaseAll();
        await begin.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(HugeChunkCount - 1), "the last chunk");
        Assert.InRange((await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts)).GetProperty("documentHeight").GetDouble(), 1, LayoutLimitPixels);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task Begin_CreatesSizedPlaceholders_AndAsksForTheVisibleChunkThenItsNeighbours() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };

        var begin = host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first chunk request");
        await Task.Delay(RequestSettle);

        // Nothing is shown yet, so the window opens on the first chunk and fetches the two after it; nothing before it exists.
        Assert.Equal([0, 1, 2], Assert.Single(server.Batches));
        var facts = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts);
        Assert.Equal(WindowedTestChunks.ChunkCount, facts.GetProperty("count").GetInt32());
        Assert.Empty(facts.GetProperty("loaded").EnumerateArray());
        Assert.True(facts.GetProperty("windowed").GetBoolean());
        Assert.False(begin.IsCompleted, "The load completed before the page had a chunk.");

        // Chunks of the same length get the same estimate, which comes from the model's typical document, not from anything measured.
        var heights = Doubles(facts, "heights");
        Assert.All(heights, height => Assert.InRange(height, heights[0] - HeightTolerance, heights[0] + HeightTolerance));
        Assert.InRange(heights[0] / WindowedTestChunks.ChunkChars, MinEstimatedPxPerChar, MaxEstimatedPxPerChar);
        var expectedDocument = heights.Sum() + facts.GetProperty("padding").GetDouble();
        Assert.InRange(facts.GetProperty("documentHeight").GetDouble(), expectedDocument - HeightTolerance, expectedDocument + HeightTolerance);

        server.ReleaseAll();
        await begin.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([0, 1, 2]), "the first three chunks");

        Assert.Single(host.PageMessageTypes, MarkdownSurfaceWindowedScripts.WindowReadyMessageType);
        Assert.DoesNotContain("rendered", host.PageMessageTypes);
        await AssertPlaceholdersFollowTheMeasuredAverageAsync(host);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ScrollingFar_AsksForTheChunksThere_AndDropsTheOldOnesBeyondTheBudget() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, SmallBudgetChunks));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([0, 1, 2]), "the first three chunks");

        // Until the page has measured the chunk it still shows the estimate, which is not the height the chunk keeps once dropped.
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsMeasured(0), "the first chunk to be laid out and measured");
        var firstHeight = (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkHeight(0))).GetDouble();

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([FarChunk - 1, FarChunk, FarChunk + 1, FarChunk + 2]), "the chunks around the far place, and only them");

        // The reader waited at the far place, so what was asked for there is the visible chunk, then its neighbours.
        Assert.Equal([FarChunk, FarChunk + 1, FarChunk - 1, FarChunk + 2], server.Batches[^1]);
        Assert.Equal([0, 1, 2], host.ChunkReleases.SelectMany(release => release.Indexes));
        Assert.All(host.ChunkReleases, release => Assert.Equal(host.Surface.CurrentGeneration, release.Generation));
        var facts = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts);
        var heights = Doubles(facts, "heights");
        Assert.InRange(heights[0], firstHeight - HeightTolerance, firstHeight + HeightTolerance);
        Assert.Empty(LoadedAmong(facts, 0, 1, 2));
        var expectedDocument = heights.Sum() + facts.GetProperty("padding").GetDouble();
        Assert.InRange(facts.GetProperty("documentHeight").GetDouble(), expectedDocument - HeightTolerance, expectedDocument + HeightTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AChunkAboveTheWindow_LaidOutAsTheWindowNearsIt_DoesNotMoveWhatTheReaderSees(bool nativeAnchoring) => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);

        // The chunks above the reader are twice as tall as the average, so the height believed for each is far off until the browser lays it out.
        server.Render = index => WindowedTestChunks.Html(index, index < OpenChunk ? 2 * WindowedTestChunks.PartsPerChunk : WindowedTestChunks.PartsPerChunk, string.Empty);

        // The browser lays the chunk above out if it arrives while the window is still at the top of the open chunk, which would leave nothing to shift later.
        server.Held.Add(OpenChunk - 1);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget, OpenChunk, WindowedTestChunks.HeadingId(OpenChunk, HeadingPart)));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([OpenChunk - 2, OpenChunk, OpenChunk + 1, OpenChunk + 2]), "the chunks around the opening one");
        if (!nativeAnchoring)
        {
            await host.EvaluateAsync(DisableAnchoring);
        }

        var first = WindowedTestChunks.HeadingId(OpenChunk, 0);
        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        server.Release(index => index == OpenChunk - 1);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(OpenChunk - 1), "the chunk above");
        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        var estimated = await PlaceholderHeightAsync(host, OpenChunk - 1);

        // The first heading of the chunk at the top of the window brings the end of the chunk before it within reach, and the browser lays that chunk out.
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(first, HeadingOffset));
        await host.WaitUntilAsync(async () => await PlaceholderHeightAsync(host, OpenChunk - 1) > estimated + ShiftedByEstimate, "the chunk above to be laid out");
        await host.SettledTopAsync(first);

        Assert.Equal(HeadingOffset, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.TopOf(first))).GetDouble(), StableTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ScrollToChunkHeading_IntoAnUnloadedChunk_EndsWithTheHeadingAtTheTop_AndANewerJumpWins() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        var generation = host.Surface.CurrentGeneration;

        // The first jump waits for its chunk, and a second one replaces it before that chunk arrives.
        server.Held.Add(FarChunk);
        host.Surface.ScrollToChunkHeading(generation, FarChunk, WindowedTestChunks.HeadingId(FarChunk, HeadingPart));
        await host.WaitUntilAsync(() => server.Withheld.Contains(FarChunk), "the page to ask for the first target chunk");
        host.Surface.ScrollToChunkHeading(generation, FarthestChunk, WindowedTestChunks.HeadingId(FarthestChunk, HeadingPart));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(FarthestChunk), "the second target chunk");
        server.Release(index => index == FarChunk);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(FarChunk), "the stale target chunk");

        Assert.Equal(HeadingRestOffset, await host.SettledTopAsync(WindowedTestChunks.HeadingId(FarthestChunk, HeadingPart)), StableTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ContentGrowingAboveTheReaderInsideALoadedChunk_DoesNotMoveIt() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget, OpenChunk, null));
        var heading = WindowedTestChunks.HeadingId(OpenChunk, HeadingPart);

        // The chunk straddles the top edge, so only an element-level correction can keep the heading in place.
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(heading, HeadingAboveViewport));
        var before = await host.SettledTopAsync(heading);
        Assert.Equal(HeadingAboveViewport, before, StableTolerance);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.GrowBlockAfter(WindowedTestChunks.HeadingId(OpenChunk, GrownPart), GrownHeight));
        await host.SettledTopAsync(heading);

        Assert.Equal(before, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.TopOf(heading))).GetDouble(), StableTolerance);
    });

    [Fact]
    public Task LinkToAnIdInAnUnloadedChunk_ReportsAnchorMissing_WhileOneToLoadedContentJustScrolls() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        var missing = $"#{WindowedTestChunks.HeadingId(FarChunk, HeadingPart)}";
        var present = $"#{WindowedTestChunks.HeadingId(0, HeadingPart)}";
        server.Render = index => WindowedTestChunks.Html(index, WindowedTestChunks.PartsPerChunk, $"<p><a href=\"{missing}\">far</a> <a href=\"{present}\">near</a></p>");
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        var scrolled = (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(0, InsideChunk))).GetDouble();

        Assert.True((await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.Click(missing))).GetBoolean());
        await host.WaitUntilAsync(() => host.AnchorMisses.Count > 0, "the missing anchor to be reported");
        var request = Assert.Single(host.AnchorMisses);
        Assert.Equal(WindowedTestChunks.HeadingId(FarChunk, HeadingPart), request.Id);
        Assert.Equal(host.Surface.CurrentGeneration, request.Generation);
        Assert.Equal(scrolled, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts)).GetProperty("scrollY").GetDouble());
        Assert.DoesNotContain(FarChunk, server.Requested);

        Assert.True((await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.Click(present))).GetBoolean());
        Assert.Equal(HeadingRestOffset, await host.SettledTopAsync(WindowedTestChunks.HeadingId(0, HeadingPart)), StableTolerance);
        Assert.Single(host.AnchorMisses);
    });

    [Fact]
    public Task RequestsAreNeverRepeated_WhileTheHostIsSlow_AndEverythingArrivesOnceItAnswers() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };
        var begin = host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first request");

        // The reader leaves and comes back while nothing has been answered.
        foreach (var chunk in new[] { FarChunk, 0, FarChunk })
        {
            await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(chunk, InsideChunk));
            await Task.Delay(RequestSettle);
        }

        Assert.Equal(server.Requested.Count, server.Requested.Distinct().Count());
        Assert.Contains(FarChunk, server.Requested);

        server.HoldAll = false;
        server.ReleaseAll();
        await begin.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(FarChunk), "the far chunk to arrive after all");
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task AChunkOfAnOlderGeneration_IsIgnored_ByTheHostAndByThePage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        server.Held.Add(StaleChunk);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        await host.WaitUntilAsync(() => server.Withheld.Contains(StaleChunk), "the chunk to be requested");
        var oldGeneration = host.Surface.CurrentGeneration;

        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(SecondDocumentChunks, AllChunksBudget));
        Assert.Equal(oldGeneration + 1, host.Surface.CurrentGeneration);

        // Replies of the first document come after the second began, so the host drops them before they reach the page.
        server.Release(index => index == StaleChunk);
        host.Surface.ShowChunk(oldGeneration, HostStaleChunk, StaleMarker);

        // A message that did get through is dropped by the page, which checks the generation itself.
        host.WebView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "chunk", generation = oldGeneration, index = PageStaleChunk, html = StaleMarker }));
        await Task.Delay(RequestSettle);

        var facts = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts);
        Assert.Equal(SecondDocumentChunks, facts.GetProperty("count").GetInt32());
        Assert.False((await host.EvaluateAsync($"document.getElementById('doc').textContent.includes('{StaleMarker}')")).GetBoolean(), "A chunk of the first document reached the second.");
        Assert.DoesNotContain(HostStaleChunk, server.Requested);
    });

    [Fact]
    public Task ASecondWindowedDocument_ReplacesTheFirst_AndEndsItsLoad() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };
        var first = host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first document's request");

        server.HoldAll = false;
        var second = host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(SecondDocumentChunks, AllChunksBudget));
        await second.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout));

        var facts = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts);
        Assert.Equal(SecondDocumentChunks, facts.GetProperty("count").GetInt32());
        Assert.Single(host.PageMessageTypes, MarkdownSurfaceWindowedScripts.WindowReadyMessageType);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([0, 1, 2]), "the second document's first chunks");
    });

    [Fact]
    public Task ActiveHeading_FollowsTheLoadedHeadings_AndStaysQuietOverUnloadedChunks() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        server.Held.Add(FarChunk);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(WindowedTestChunks.HeadingId(0, HeadingPart), SpyOffset));
        await host.WaitUntilAsync(() => host.ActiveHeadings.LastOrDefault() == WindowedTestChunks.HeadingId(0, HeadingPart), "the heading near the top to become active");

        // The chunk at the reading line is only a placeholder, so no heading can be named for it.
        var reported = host.ActiveHeadings.Count;
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await Task.Delay(RequestSettle);
        Assert.Equal(reported, host.ActiveHeadings.Count);

        server.Release(index => index == FarChunk);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(FarChunk), "the far chunk");
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(WindowedTestChunks.HeadingId(FarChunk, HeadingPart), SpyOffset));
        await host.WaitUntilAsync(() => host.ActiveHeadings.LastOrDefault() == WindowedTestChunks.HeadingId(FarChunk, HeadingPart), "the heading in the far chunk to become active");
    });

    [Fact]
    public Task PreparePrint_RendersTheLazyBlocksOfTheLoadedChunks() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        var blocks = string.Concat(new MarkdownDocumentRenderer().Render(LazyBlocksMarkdown, CancellationToken.None).Select(section => section.Html));
        server.Render = index => index == 0 ? WindowedTestChunks.HtmlWithBlockAfter(0, BlockPart, blocks) : WindowedTestChunks.Html(index);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));

        var before = await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks);
        Assert.Equal(0, before.GetProperty("renderedDiagrams").GetInt32());

        Assert.True(await host.Surface.PreparePrintAsync(), "The page did not answer printReady in time.");

        var after = await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks);
        Assert.Equal(LazyDiagrams, after.GetProperty("renderedDiagrams").GetInt32());
        Assert.Equal(LazyMath, after.GetProperty("renderedMath").GetInt32());
        Assert.Equal(1, after.GetProperty("highlightedCode").GetInt32());
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ADroppedChunk_LeavesNothingBehindInThePage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);

        // The code block sits below the first screen, so the page keeps it registered for highlighting when it comes near.
        server.Render = index => index == 0 ? WindowedTestChunks.HtmlWithBlockAfter(0, BlockPart, LeakBlock) : WindowedTestChunks.Html(index);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, SmallBudgetChunks));
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.TrackWeakly(LeakCodeId));
        await CollectGarbageAsync(host);
        Assert.False((await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.TrackedIsCollected)).GetBoolean(), "The check collected an element that is still in the page.");

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await host.WaitUntilAsync(() => host.ChunkReleases.SelectMany(release => release.Indexes).Contains(0), "the first chunk to be dropped");

        await host.WaitUntilAsync(
            async () =>
            {
                await CollectGarbageAsync(host);
                return (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.TrackedIsCollected)).GetBoolean();
            },
            "the dropped chunk's code block to be garbage collected");
    });

    [Fact]
    public Task OpeningAtAnAnchor_PutsTheHeadingAtTheTop_AndKeepPositionRestoresItsOldOffset() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        var heading = WindowedTestChunks.HeadingId(OpenChunk, HeadingPart);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget, OpenChunk, heading));

        Assert.Equal(OpenChunk, server.Batches[0][0]);
        Assert.Equal(HeadingRestOffset, await host.SettledTopAsync(heading), StableTolerance);

        // A reload that keeps the position puts the heading back where the reader had it, not at the top.
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(heading, ReloadedOffset));
        await host.BeginWindowedAsync(documentPath, true, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget, OpenChunk, heading)).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        Assert.Equal(ReloadedOffset, await host.SettledTopAsync(heading), StableTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ZoomChange_ResizesTheUnmeasuredChunksToTheNewColumn_AndTheWindowKeepsWorking() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([0, 1, 2]), "the first three chunks");

        // The placeholders only take the measured average a moment after the first chunk is measured, so what they are sized to is compared with that chunk, not with what they showed at first.
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsMeasured(0), "the first chunk to be laid out and measured");
        var measured = await MeasuredHeightAsync(host);

        // At this zoom the viewport is narrower than the page's column, so text wraps more and everything gets taller.
        host.Surface.ZoomFactor = ZoomFactor;
        await host.WaitUntilAsync(async () => await MeasuredHeightAsync(host) > measured * MinZoomGrowth && await PlaceholderMatchesMeasuredAsync(host), "the placeholders to follow the narrower column");
        Assert.InRange(await MeasuredHeightAsync(host) / measured, MinZoomGrowth, MaxZoomGrowth);
        Assert.InRange(await PlaceholderHeightAsync(host, UnmeasuredChunk) / measured, MinZoomGrowth, MaxZoomGrowth);

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(FarChunk), "a chunk to load at the new zoom");

        host.Surface.ZoomFactor = 1;
        await host.WaitUntilAsync(async () => IsWithinPlaceholderTolerance(await PlaceholderHeightAsync(host, UnmeasuredChunk), measured), "the placeholders to follow the wider column");
        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        Assert.InRange(await PlaceholderHeightAsync(host, UnmeasuredChunk), measured * (1 - PlaceholderTolerance), measured * (1 + PlaceholderTolerance));
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task AClassicDocument_AfterAWindowedOne_TakesOverThePageCleanly() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await BeginAndWaitAsync(host, WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, AllChunksBudget));
        var classicPath = Path.Combine(folder, ClassicFileName);
        File.WriteAllText(classicPath, $"# {ClassicTitle}\n\n{ClassicFiller}## Second heading\n\n{ClassicFiller}");

        await host.ShowAsync(classicPath);

        var facts = await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts);
        Assert.False(facts.GetProperty("windowed").GetBoolean());
        Assert.Equal(0, facts.GetProperty("count").GetInt32());
        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocumentSummary(StaleMarker));
        Assert.Equal(ClassicTitle, page.GetProperty("title").GetString());
        host.Surface.ScrollToHeading("second-heading");
        await host.WaitUntilAsync(() => host.ActiveHeadings.LastOrDefault() == "second-heading", "the classic scroll spy to report");
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    private static async Task<double> PlaceholderHeightAsync(MarkdownSurfaceTestHost host, int chunk) =>
        (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkHeight(chunk))).GetDouble();

    private static Task<double> MeasuredHeightAsync(MarkdownSurfaceTestHost host) => PlaceholderHeightAsync(host, MeasuredChunk);

    // Every chunk of the document is alike, so the placeholder of an unseen one is sized to the chunk that was laid out.
    private static async Task<bool> PlaceholderMatchesMeasuredAsync(MarkdownSurfaceTestHost host) =>
        IsWithinPlaceholderTolerance(await PlaceholderHeightAsync(host, UnmeasuredChunk), await MeasuredHeightAsync(host));

    private static bool IsWithinPlaceholderTolerance(double height, double expected) =>
        Math.Abs(height - expected) <= expected * PlaceholderTolerance;

    private static Task CollectGarbageAsync(MarkdownSurfaceTestHost host) =>
        host.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(CollectGarbageMethod, EmptyParameters);

    private static string[] Strings(JsonElement element, string property) =>
        [.. element.GetProperty(property).EnumerateArray().Select(item => item.GetString() ?? string.Empty)];

    private static IReadOnlyList<int> LoadedAmong(JsonElement facts, params int[] indexes) =>
        [.. indexes.Where(index => facts.GetProperty("loaded").EnumerateArray().Any(loaded => loaded.GetInt32() == index))];

    private static double[] Doubles(JsonElement element, string property) =>
        [.. element.GetProperty(property).EnumerateArray().Select(item => item.GetDouble())];

    private static async Task AssertPlaceholdersFollowTheMeasuredAverageAsync(MarkdownSurfaceTestHost host)
    {
        // Only the chunk in the window is laid out and measured; the average height per character sizes every other chunk, loaded or not, within a moment.
        await host.WaitUntilAsync(
            async () =>
            {
                var heights = Doubles(await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts), "heights");
                return heights.Skip(1).All(height => Math.Abs(height - heights[0]) <= heights[0] * AverageTolerance);
            },
            "the other chunks to take the measured average");
    }

    private async Task BeginAndWaitAsync(MarkdownSurfaceTestHost host, WindowedDocumentLayout layout) =>
        await host.BeginWindowedAsync(documentPath, false, layout).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
}

/// <summary>Checks shared by the windowed page tests.</summary>
internal static class MarkdownSurfaceWindowedChecks
{
    public static void AssertPageIsClean(MarkdownSurfaceTestHost host, JsonElement page)
    {
        Assert.True(page.GetProperty("probeInstalled").GetBoolean(), "The CSP and error probe was not injected before the page loaded.");
        Assert.Empty(page.GetProperty("cspViolations").EnumerateArray());
        Assert.Empty(page.GetProperty("pageErrors").EnumerateArray());
        Assert.Empty(host.ConsoleProblems);
        Assert.Empty(host.ScriptFailures);
        Assert.False(host.IsHostWindowVisible, "The host window became visible.");
    }
}
