using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using cMdViewer.Services;
using Microsoft.Web.WebView2.Core;

namespace cMdViewer.Tests;

/// <summary>Print preparation and renderer-crash recovery of the real surface in a live WebView2 whose host window is never shown.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceRecoveryTests : IDisposable
{
    private const string FirstFileName = "first.md";
    private const string SecondFileName = "second.md";
    private const string FirstTitle = "Before the crash";
    private const string SecondTitle = "After the crash";
    private const string CrashRendererMethod = "Page.crash";
    private const string EmptyParameters = "{}";
    private const string ReadyMessageType = "ready";
    private const int ReadyMessagesAfterReload = 2;

    // Longer than the surface's print preparation timeout, so the page cannot answer in time.
    private const int FreezeMilliseconds = 8000;

    // Short enough that the page answers before the default wait would end, so only a shorter wait can miss the answer.
    private const int ShortFreezeMilliseconds = 3000;

    private static readonly TimeSpan PrintPreparationTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ShortPrintPreparationTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LongPrintPreparationTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TimerTolerance = TimeSpan.FromMilliseconds(200);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerRecovery").FullName;
    private readonly string firstPath;
    private readonly string secondPath;

    public MarkdownSurfaceRecoveryTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
        firstPath = Path.Combine(folder, FirstFileName);
        secondPath = Path.Combine(folder, SecondFileName);
        File.WriteAllText(firstPath, $"# {FirstTitle}\n\nFirst body.\n");
        File.WriteAllText(secondPath, $"# {SecondTitle}\n\nSecond body.\n");
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task PreparePrint_WhenThePageNeverAnswers_GivesUpAfterTheTimeout() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(firstPath);
        var freeze = host.EvaluateAsync(MarkdownSurfaceTestScripts.Freeze(FreezeMilliseconds));
        await host.WaitUntilAsync(() => host.PageMessageTypes.Contains(MarkdownSurfaceTestScripts.FrozenMessageType), "the page to freeze");

        var clock = Stopwatch.StartNew();
        var prepared = await host.Surface.PreparePrintAsync();
        clock.Stop();
        await freeze.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);

        Assert.False(prepared);
        Assert.True(clock.Elapsed >= PrintPreparationTimeout - TimerTolerance, $"Preparation gave up after {clock.Elapsed}.");
        Assert.False(host.IsHostWindowVisible, "The host window became visible.");
    });

    [Fact]
    public Task PreparePrint_WithAShorterTimeout_GivesUpAfterThatTime_ThoughThePageAnswersWithinTheDefault() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(firstPath);
        var freeze = host.EvaluateAsync(MarkdownSurfaceTestScripts.Freeze(ShortFreezeMilliseconds));
        await host.WaitUntilAsync(() => host.PageMessageTypes.Contains(MarkdownSurfaceTestScripts.FrozenMessageType), "the page to freeze");

        var clock = Stopwatch.StartNew();
        var prepared = await host.Surface.PreparePrintAsync(ShortPrintPreparationTimeout);
        clock.Stop();
        await freeze.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);

        Assert.False(prepared);
        Assert.True(clock.Elapsed >= ShortPrintPreparationTimeout - TimerTolerance, $"Preparation gave up after {clock.Elapsed}.");
    });

    [Fact]
    public Task PreparePrint_WithALongerTimeout_WaitsForAPageThatAnswersAfterTheDefaultWouldHaveGivenUp() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(firstPath);
        var freeze = host.EvaluateAsync(MarkdownSurfaceTestScripts.Freeze(FreezeMilliseconds));
        await host.WaitUntilAsync(() => host.PageMessageTypes.Contains(MarkdownSurfaceTestScripts.FrozenMessageType), "the page to freeze");

        var clock = Stopwatch.StartNew();
        var prepared = await host.Surface.PreparePrintAsync(LongPrintPreparationTimeout);
        clock.Stop();
        await freeze.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);

        Assert.True(prepared, "The page answered after the freeze, which is inside the longer timeout.");
        Assert.True(clock.Elapsed > PrintPreparationTimeout, $"The page answered after {clock.Elapsed}, so the wait never outlasted the default.");
    });

    [Fact]
    public Task RenderProcessCrash_ReloadsTheViewerAndShowsDocumentsAgain() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var failures = new List<SurfaceProcessFailure>();
        host.Surface.ProcessFailed += (_, failure) => failures.Add(failure);
        await host.ShowAsync(firstPath);

        // The protocol call never gets an answer from the renderer it kills, so its outcome is only observed.
        var crash = host.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(CrashRendererMethod, EmptyParameters);
        _ = crash.ContinueWith(static task => task.Exception, TaskScheduler.Default);
        await host.WaitUntilAsync(() => failures.Count > 0, "the surface to report the renderer crash");
        await host.WaitUntilAsync(() => host.PageMessageTypes.Count(type => type == ReadyMessageType) == ReadyMessagesAfterReload, "the viewer to load again");
        await host.ShowAsync(secondPath);

        Assert.Equal(new SurfaceProcessFailure(nameof(CoreWebView2ProcessFailedKind.RenderProcessExited), true), Assert.Single(failures));
        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocumentSummary(FirstTitle));
        Assert.Equal(SecondTitle, page.GetProperty("title").GetString());
        Assert.False(host.IsHostWindowVisible, "The host window became visible.");
    });
}
