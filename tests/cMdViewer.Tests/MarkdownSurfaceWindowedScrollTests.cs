using System.Globalization;
using System.IO;
using System.Windows.Media;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>A reader scrolling a windowed document: the page must never take back a step the reader made, and must still offset a layout shift that lands in the same frame.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceWindowedScrollTests : IDisposable
{
    private const string DocumentFileName = "scrolling.md";
    private const string DisableAnchoring = "document.documentElement.style.overflowAnchor = 'none'; true";

    // Chunks of about a thousand pixels, so a few hundred small steps cross dozens of chunk boundaries.
    private const int SmallChunkParts = 6;
    private const int SmallChunkChars = 2_500;
    private const int StepCount = 350;
    private const int StepPixels = 100;
    private const int StepIntervalMilliseconds = 16;

    // The page offsets a shift in whole device pixels and carries the rest, so a step may land a fraction of a pixel off.
    private const double StepTolerance = 1;
    private const double StableTolerance = 1.5;

    private const int OpenChunk = 20;
    private const int HeadingPart = 100;

    // Where the first heading of the open chunk rests on screen: clear of the chunk above before the scroll, and just inside its reach after it.
    private const double HeadingFarAbove = -2000;
    private const double HeadingJustInReach = -200;
    private const double ShiftedByEstimate = 1000;
    private const double StepUpAfterTheLayout = 60;

    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedScroll").FullName;
    private readonly string documentPath;

    public MarkdownSurfaceWindowedScrollTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
        documentPath = Path.Combine(folder, DocumentFileName);
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SmallTimedSteps_AcrossManyChunkBoundaries_AreNeverTakenBack(bool nativeAnchoring) => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { Render = index => WindowedTestChunks.Html(index, SmallChunkParts, string.Empty) };
        var layout = new WindowedDocumentLayout([.. Enumerable.Repeat(SmallChunkChars, WindowedTestChunks.ChunkCount)], WindowedTestChunks.ChunkCount * SmallChunkChars, null, null);
        await host.BeginWindowedAsync(documentPath, false, layout).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(0), "the first chunk");
        if (!nativeAnchoring)
        {
            await host.EvaluateAsync(DisableAnchoring);
        }

        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScrollScripts.StartSteps(StepPixels, StepCount, StepIntervalMilliseconds, StableTolerance));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScrollScripts.StepsDone, "the reader's steps to finish");
        await MarkdownSurfaceWindowedScripts.SettleAsync(host);

        var steps = await host.EvaluateAsync(MarkdownSurfaceWindowedScrollScripts.StepFacts);
        var requested = steps.GetProperty("requested").GetDouble();
        Assert.Equal(StepCount * StepPixels, requested);
        Assert.Equal(requested, steps.GetProperty("applied").GetDouble(), StepTolerance);
        Assert.True(steps.GetProperty("now").GetDouble() < steps.GetProperty("documentHeight").GetDouble() - steps.GetProperty("innerHeight").GetDouble(), "The steps ran into the end of the document.");
        Assert.Empty(steps.GetProperty("drifts").EnumerateArray().Select(drift => $"the content moved {drift.GetProperty("drift").GetDouble().ToString(CultureInfo.InvariantCulture)} px on its own before step {drift.GetProperty("tick").GetInt32()}"));
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AShiftAboveTheReader_InTheFrameOfAScroll_IsOffsetWithoutLosingTheScroll(bool nativeAnchoring) => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        var first = await OpenFarBelowATallChunkAsync(host, server, nativeAnchoring);

        // One scroll brings the end of the tall chunk above into reach, so the browser lays it out in the very frame of the scroll.
        var estimated = await PlaceholderHeightAsync(host, OpenChunk - 1);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScrollScripts.ScrollBy(HeadingFarAbove - HeadingJustInReach));
        await host.WaitUntilAsync(async () => await PlaceholderHeightAsync(host, OpenChunk - 1) > estimated + ShiftedByEstimate, "the chunk above to be laid out");

        Assert.Equal(HeadingJustInReach, await host.SettledTopAsync(first), StableTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AStepTakenRightAfterALayoutShift_IsNotUndoneWhenThePageHearsOfIt(bool nativeAnchoring) => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        var first = await OpenFarBelowATallChunkAsync(host, server, nativeAnchoring);

        // The browser tells the page that a chunk was laid out only after the layout pass, and a step of the reader can come in between.
        var estimated = await PlaceholderHeightAsync(host, OpenChunk - 1);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScrollScripts.ScrollThenStepAfterTheLayout(HeadingFarAbove - HeadingJustInReach, -StepUpAfterTheLayout, OpenChunk - 1, estimated + ShiftedByEstimate));
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScrollScripts.StepTaken, "the reader's step after the layout");
        await host.WaitUntilAsync(async () => await PlaceholderHeightAsync(host, OpenChunk - 1) > estimated + ShiftedByEstimate, "the chunk above to be laid out");

        Assert.Equal(HeadingJustInReach + StepUpAfterTheLayout, await host.SettledTopAsync(first), StableTolerance);
        MarkdownSurfaceWindowedChecks.AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    private static async Task<double> PlaceholderHeightAsync(MarkdownSurfaceTestHost host, int chunk) =>
        (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ChunkHeight(chunk))).GetDouble();

    /// <summary>Opens deep inside a chunk whose neighbour above is twice as tall as the page believes, and rests far below that neighbour, which arrives only once nothing needs it; returns the id of the first heading of the open chunk.</summary>
    private async Task<string> OpenFarBelowATallChunkAsync(MarkdownSurfaceTestHost host, WindowedChunkServer server, bool nativeAnchoring)
    {
        server.Render = index => WindowedTestChunks.Html(index, index < OpenChunk ? 2 * WindowedTestChunks.PartsPerChunk : WindowedTestChunks.PartsPerChunk, string.Empty);

        // The page lays the chunk above out if it arrives while the window is still at the top of the open chunk, which would leave nothing to shift later.
        server.Held.Add(OpenChunk - 1);
        var layout = WindowedTestChunks.Layout(WindowedTestChunks.ChunkCount, WindowedTestChunks.ChunkCount, OpenChunk, WindowedTestChunks.HeadingId(OpenChunk, HeadingPart));
        await host.BeginWindowedAsync(documentPath, false, layout).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.LoadedChunksAre([OpenChunk - 2, OpenChunk, OpenChunk + 1, OpenChunk + 2]), "the chunks around the opening one");
        if (!nativeAnchoring)
        {
            await host.EvaluateAsync(DisableAnchoring);
        }

        var first = WindowedTestChunks.HeadingId(OpenChunk, 0);
        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIdTo(first, HeadingFarAbove));
        Assert.Equal(HeadingFarAbove, await host.SettledTopAsync(first), StableTolerance);

        server.Release(index => index == OpenChunk - 1);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(OpenChunk - 1), "the chunk above");
        await MarkdownSurfaceWindowedScripts.SettleAsync(host);
        Assert.Equal(HeadingFarAbove, await host.SettledTopAsync(first), StableTolerance);
        return first;
    }
}

/// <summary>Page scripts that play a reader's scroll steps and record what the page did to them.</summary>
internal static class MarkdownSurfaceWindowedScrollScripts
{
    public const string StepsDone = "window.__steps.done === true";

    public const string StepTaken = "window.__stepTaken === true";

    public const string StepFacts = """
        (() => ({
            requested: window.__steps.requested,
            applied: window.__steps.applied,
            now: scrollY,
            drifts: window.__steps.drifts,
            documentHeight: document.documentElement.scrollHeight,
            innerHeight,
        }))()
        """;

    /// <summary>Scrolls a fixed distance every interval, and notes any heading that is not where the previous step left it, which is what a step taken back looks like.</summary>
    public static string StartSteps(int step, int count, int intervalMilliseconds, double tolerance) => $$"""
        (() => {
            const steps = { requested: 0, applied: 0, drifts: [], done: false };
            window.__steps = steps;
            const firstHeadingInView = () => [...document.querySelectorAll('#doc h2')].find(heading => heading.getBoundingClientRect().top > 0);
            let reference = null;
            let referenceTop = 0;
            let taken = 0;
            const tick = () => {
                if (reference?.isConnected) {
                    const drift = reference.getBoundingClientRect().top - referenceTop;
                    if (Math.abs(drift) > {{tolerance.ToString(CultureInfo.InvariantCulture)}}) {
                        steps.drifts.push({ tick: taken, drift });
                    }
                }

                const before = scrollY;
                scrollBy(0, {{step}});
                steps.requested += {{step}};
                steps.applied += scrollY - before;
                reference = firstHeadingInView();
                referenceTop = reference?.getBoundingClientRect().top ?? 0;
                if (++taken < {{count}}) {
                    setTimeout(tick, {{intervalMilliseconds}});
                    return;
                }

                steps.done = true;
            };
            setTimeout(tick, 0);
            return true;
        })()
        """;

    public static string ScrollBy(double pixels) =>
        $"(() => {{ scrollBy(0, {pixels.ToString(CultureInfo.InvariantCulture)}); return scrollY; }})()";

    /// <summary>Scrolls, then takes one more step the moment the layout pass that grew the chunk past the height is done, before the page is told of that layout.</summary>
    public static string ScrollThenStepAfterTheLayout(double pixels, double stepPixels, int chunk, double grownBeyond) => $$"""
        (() => {
            window.__stepTaken = false;
            const section = document.querySelector('#doc > .chunk[data-chunk="{{chunk}}"]');
            const observer = new ResizeObserver(() => {
                if (section.getBoundingClientRect().height <= {{grownBeyond.ToString(CultureInfo.InvariantCulture)}}) {
                    return;
                }

                observer.disconnect();
                scrollBy(0, {{stepPixels.ToString(CultureInfo.InvariantCulture)}});
                window.__stepTaken = true;
            });
            observer.observe(document.getElementById('doc'));
            scrollBy(0, {{pixels.ToString(CultureInfo.InvariantCulture)}});
            return scrollY;
        })()
        """;
}
