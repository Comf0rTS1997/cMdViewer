using System.IO;
using System.Windows.Media;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>How the real surface tells loads apart: generations, superseding, cancellation and the page's late messages.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceWindowedHostTests : IDisposable
{
    private const string DocumentFileName = "windowed.md";
    private const string ClassicFileName = "classic.md";
    private const string CrashRendererMethod = "Page.crash";
    private const string EmptyParameters = "{}";
    private const string ReadyMessageType = "ready";
    private const int ReadyMessagesAfterReload = 2;
    private const int StaleRequestedChunk = 7;
    private const int StaleGeneration = 1;
    private const int ChunkCount = 10;
    private const int BudgetChunks = 10;

    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedHost").FullName;
    private readonly string documentPath;
    private readonly string classicPath;

    public MarkdownSurfaceWindowedHostTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
        documentPath = Path.Combine(folder, DocumentFileName);
        classicPath = Path.Combine(folder, ClassicFileName);
        File.WriteAllText(classicPath, "# Classic\n\nBody.\n");
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task CurrentGeneration_IsKnownAtOnce_AndAdvancesWithEveryLoad() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        Assert.Equal(0, host.Surface.CurrentGeneration);

        var first = host.BeginWindowedAsync(documentPath, false, Layout());
        var generation = host.Surface.CurrentGeneration;
        await first.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.BeginWindowedAsync(documentPath, false, Layout()).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        var windowed = host.Surface.CurrentGeneration;
        await host.ShowAsync(classicPath);

        Assert.Equal(1, generation);
        Assert.Equal(generation + 1, windowed);
        Assert.Equal(windowed + 1, host.Surface.CurrentGeneration);
        Assert.All(server.Generations, requested => Assert.InRange(requested, generation, windowed));
    });

    [Fact]
    public Task AWindowedLoad_EndsWhenItsCallerCancels_OrAClassicDocumentTakesOver() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };
        using var cancellation = new CancellationTokenSource();

        var cancelled = host.Surface.BeginWindowedDocumentAsync(documentPath, false, Layout(), cancellation.Token);
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first request");
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout));

        var superseded = host.BeginWindowedAsync(documentPath, false, Layout());
        await host.WaitUntilAsync(() => server.Batches.Count > 1, "the second request");
        await host.ShowAsync(classicPath);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => superseded.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout));

        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocumentSummary("none"));
        Assert.Equal("Classic", page.GetProperty("title").GetString());
    });

    [Fact]
    public Task MessagesOfAnOlderLoad_NeverReachTheHostEventsOrCompleteANewerLoad() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface);
        await host.BeginWindowedAsync(documentPath, false, Layout()).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        server.HoldAll = true;
        var second = host.BeginWindowedAsync(documentPath, false, Layout());
        await host.WaitUntilAsync(() => server.Withheld.Count > 0, "the second load's request");

        // Everything the page of the first load could still say, sent while the second one waits for its chunks.
        await host.EvaluateAsync(PostStaleMessages);
        await Task.Delay(Settle);

        Assert.DoesNotContain(StaleRequestedChunk, server.Requested);
        Assert.Empty(host.ChunkReleases);
        Assert.Empty(host.AnchorMisses);
        Assert.False(second.IsCompleted, "A stale windowReady completed the newer load.");
        server.HoldAll = false;
        server.ReleaseAll();
        await second.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
    });

    [Fact]
    public Task RenderProcessCrash_EndsAPendingWindowedLoad_AndANewOneWorksOnTheReloadedPage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };
        var failures = new List<SurfaceProcessFailure>();
        host.Surface.ProcessFailed += (_, failure) => failures.Add(failure);
        var pending = host.BeginWindowedAsync(documentPath, false, Layout());
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first request");

        var crash = host.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(CrashRendererMethod, EmptyParameters);
        _ = crash.ContinueWith(static task => task.Exception, TaskScheduler.Default);
        await host.WaitUntilAsync(() => failures.Count > 0, "the surface to report the crash");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout));
        await host.WaitUntilAsync(() => host.PageMessageTypes.Count(type => type == ReadyMessageType) == ReadyMessagesAfterReload, "the viewer to load again");

        server.HoldAll = false;
        await host.BeginWindowedAsync(documentPath, false, Layout()).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(0), "the first chunk on the reloaded page");
        Assert.False(host.IsHostWindowVisible, "The host window became visible.");
    });

    [Fact]
    public Task AChunkPostedWhileTheViewerReloads_WaitsForTheDocumentToBegin_ThenReachesThePage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);

        // The host answers nothing, so chunk zero can only be in the page if the surface held it back and sent it after the begin.
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true };
        Task? begin = null;
        host.Surface.ProcessFailed += (_, _) =>
        {
            // The crash handler has just started the reload, so the viewer cannot be ready yet when this runs.
            begin = host.BeginWindowedAsync(documentPath, false, Layout());
            host.Surface.ShowChunk(host.Surface.CurrentGeneration, 0, WindowedTestChunks.Html(0));
        };

        var crash = host.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(CrashRendererMethod, EmptyParameters);
        _ = crash.ContinueWith(static task => task.Exception, TaskScheduler.Default);
        await host.WaitUntilAsync(() => begin is not null, "the surface to report the crash");

        await begin!.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(0), "the held chunk to reach the page");
        Assert.NotEmpty(server.Withheld);
        Assert.False(host.IsHostWindowVisible, "The host window became visible.");
    });

    private static WindowedDocumentLayout Layout() => WindowedTestChunks.Layout(ChunkCount, BudgetChunks);

    // Generation 1 was the first load of the test, so every one of these belongs to a load that was replaced.
    private static readonly string PostStaleMessages = $$"""
        (() => {
            const stale = {{StaleGeneration}};
            chrome.webview.postMessage({ type: 'windowReady', generation: stale });
            chrome.webview.postMessage({ type: 'chunksRequested', generation: stale, indexes: [{{StaleRequestedChunk}}] });
            chrome.webview.postMessage({ type: 'chunksReleased', generation: stale, indexes: [0] });
            chrome.webview.postMessage({ type: 'anchorMissing', generation: stale, id: 'old-heading' });
            return true;
        })()
        """;
}
