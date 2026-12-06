using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using cMdViewer.Services;
using Xunit.Abstractions;

namespace cMdViewer.Tests;

/// <summary>The scrollbar of a windowed document: placeholders sized from the average height per character, which settles as chunks are read without moving the reader.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceWindowedSizingTests : IDisposable
{
    private const string DocumentFileName = "sizing.md";
    private const int ChunkCount = WindowedTestChunks.ChunkCount;
    private const int DenseFirstChunkParts = 400;
    private const int BaseParts = 120;
    private const int PartsSpread = 150;
    private const int PartsStride = 53;
    private const int OpenChunk = 20;
    private const int TinyParts = 5;
    private const int LastChunk = ChunkCount - 1;
    private const double HeadingOffset = 100;
    private const double StableTolerance = 1.5;
    private const double MinShiftedPixels = 1000;
    private const double SettledTolerance = 0.002;
    private const double ResizeIntervalMilliseconds = 100;
    private const double MinFontGrowth = 1.6;
    private const double MaxFontGrowth = 2.6;
    private const int LargeFontSize = 24;
    private const int ShortChunks = 200;
    private const int ShortChunkChars = 100;
    private const int BurstChunks = 40;
    private const int ShortHeightBase = 15;
    private const int ShortHeightSpread = 90;
    private const int ShortHeightStride = 37;
    private const string DisableAnchoring = "document.documentElement.style.overflowAnchor = 'none'; true";

    private static readonly TimeSpan SettlePoll = TimeSpan.FromMilliseconds(200);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly ITestOutputHelper output;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedSizing").FullName;
    private readonly string documentPath;

    public MarkdownSurfaceWindowedSizingTests(WpfAppFixture wpf, ITestOutputHelper output)
    {
        this.wpf = wpf;
        this.output = output;
        documentPath = Path.Combine(folder, DocumentFileName);
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task TheScrollbarSpansTheWholeFile_AndItsEstimateConvergesAsChunksAreRead() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = DenseThenVaried };
        await host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(ChunkCount, ChunkCount)).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);

        // Before the first chunk is measured every chunk is its length times the default, so the bar spans the whole file.
        var initial = await SettledTotalAsync(host);
        var heights = await HeightsAsync(host);
        Assert.Equal(initial / ChunkCount, heights[LastChunk], 1);

        // The reader moves down one chunk at a time; a chunk is measured when it is laid out in the window.
        var estimates = new List<double>();
        for (var visited = 1; visited <= ChunkCount; visited++)
        {
            await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(visited - 1, 0));
            await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(visited - 1), $"chunk {visited - 1}");
            if (visited is 1 or 5 or 10 or 20 or ChunkCount)
            {
                estimates.Add(await SettledTotalAsync(host));
            }
        }

        var truth = estimates[^1];
        var errors = estimates.Select(estimate => Math.Abs(estimate - truth) / truth).ToArray();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"true height {truth:0} px; error after 1, 5, 10, 20 and all chunks visited: {string.Join(", ", errors.Select(error => error.ToString("P1", CultureInfo.InvariantCulture)))}"));
        Assert.True(errors[3] < errors[0] / 2, $"After twenty chunks the estimate is still {errors[3]:P1} off, against {errors[0]:P1} after one.");
        Assert.Equal(0, errors[4], 3);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TheAverageCollapsing_ResizesEveryPlaceholder_WithoutMovingTheReader(bool nativeAnchoring) => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);

        // The chunk above the reader is tiny for its length and arrives late, which moves the average, and with it every placeholder, a long way.
        using var server = new WindowedChunkServer(host.Surface) { Render = index => WindowedTestChunks.Html(index, index == OpenChunk - 1 ? TinyParts : WindowedTestChunks.PartsPerChunk, string.Empty) };
        server.Held.Add(OpenChunk - 1);
        var first = WindowedTestChunks.HeadingId(OpenChunk, 0);
        await host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(ChunkCount, ChunkCount, OpenChunk, first)).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([OpenChunk - 2, OpenChunk, OpenChunk + 1, OpenChunk + 2]), "the chunks around the opening one");
        if (!nativeAnchoring)
        {
            await host.EvaluateAsync(DisableAnchoring);
        }

        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(first, HeadingOffset));
        await host.SettledTopAsync(first);
        var heightBefore = await SettledTotalAsync(host);

        server.Release(index => index == OpenChunk - 1);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(OpenChunk - 1), "the late chunk");
        var heightAfter = await SettledTotalAsync(host);
        await host.SettledTopAsync(first);

        Assert.True(Math.Abs(heightAfter - heightBefore) > MinShiftedPixels, "The placeholders did not change, so the check proves nothing.");
        Assert.Equal(HeadingOffset, (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.TopOf(first))).GetDouble(), StableTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ABurstOfMeasuredChunks_MovesThePlaceholdersInBatches_NotOncePerChunk() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true, Render = ShortChunk };
        var layout = new WindowedDocumentLayout([.. Enumerable.Repeat(ShortChunkChars, ShortChunks)], int.MaxValue, null, null);
        var begin = host.BeginWindowedAsync(documentPath, false, layout);
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first request");
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.CountStyleWrites(ShortChunks - 1));

        // Short chunks fill the window, so every one is laid out and measured as it arrives, each moving the average.
        var generation = host.Surface.CurrentGeneration;
        var clock = Stopwatch.StartNew();
        for (var index = 0; index < BurstChunks; index++)
        {
            host.Surface.ShowChunk(generation, index, ShortChunk(index));
        }

        await begin.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(BurstChunks - 1), "the last chunk of the burst");
        clock.Stop();
        await SettledTotalAsync(host);

        var writes = (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.StyleWrites)).GetDouble();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{BurstChunks} chunks in {clock.Elapsed.TotalMilliseconds:0} ms moved the last placeholder {writes} times"));
        Assert.InRange(writes, 1, (clock.Elapsed.TotalMilliseconds / ResizeIntervalMilliseconds) + 3);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task AFontSizeChange_RescalesWhatWasMeasured_AndTheLoadedChunksAreMeasuredAgain() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await host.BeginWindowedAsync(documentPath, false, WindowedTestChunks.Layout(ChunkCount, ChunkCount)).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([0, 1, 2]), "the first three chunks");
        await SettledTotalAsync(host);
        var unmeasured = (await HeightsAsync(host))[LastChunk];
        var measured = (await HeightsAsync(host))[0];

        // Text at one and a half times the size wraps over about twice as many lines of about one and a half times the height.
        host.Surface.ApplyAppearance(new SurfaceAppearance(false, "Segoe UI", "Consolas", LargeFontSize, Colors.RoyalBlue, Colors.White));
        await host.WaitUntilAsync(async () => (await HeightsAsync(host))[LastChunk] > unmeasured * MinFontGrowth, "the placeholders to follow the larger text");

        var heights = await HeightsAsync(host);
        Assert.InRange(heights[LastChunk] / unmeasured, MinFontGrowth, MaxFontGrowth);
        Assert.InRange(heights[0] / measured, MinFontGrowth, MaxFontGrowth);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    private static string DenseThenVaried(int index) =>
        WindowedTestChunks.Html(index, index == 0 ? DenseFirstChunkParts : BaseParts + ((index * PartsStride) % PartsSpread), string.Empty);

    private static string ShortChunk(int index) =>
        $"<p style=\"margin:0;height:{ShortHeightBase + ((index * ShortHeightStride) % ShortHeightSpread)}px\">chunk {index}</p>";

    private static async Task<double[]> HeightsAsync(MarkdownSurfaceTestHost host) =>
        [.. (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkFacts)).GetProperty("heights").EnumerateArray().Select(height => height.GetDouble())];

    private static async Task<double> TotalHeightAsync(MarkdownSurfaceTestHost host) => (await HeightsAsync(host)).Sum();

    /// <summary>The total once the page has stopped resizing placeholders, which it does at most every tenth of a second.</summary>
    private static async Task<double> SettledTotalAsync(MarkdownSurfaceTestHost host)
    {
        var previous = await TotalHeightAsync(host);
        while (true)
        {
            await Task.Delay(SettlePoll);
            var current = await TotalHeightAsync(host);
            if (Math.Abs(current - previous) <= previous * SettledTolerance)
            {
                return current;
            }

            previous = current;
        }
    }
}
