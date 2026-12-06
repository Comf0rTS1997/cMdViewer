using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace cMdViewer.Tests;

/// <summary>Real tabs with live WebView2s in a hidden host: closing one ends its renderer process and leaves nothing of it reachable.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceLifetimeTests : IDisposable
{
    private const string WebViewName = "WebView";
    private const string WebViewProcessName = "msedgewebview2";
    private const string FirstFileName = "first.md";
    private const string SecondFileName = "second.md";
    private const string DocumentMarkdown = "# Lifetime\n\nA zebra in the body text.\n";
    private const string FindTerm = "zebra";

    // A tab, its view model, view, WebView2 control and surface; then the window view model.
    private const int TrackedPerTab = 5;
    private const int TrackedPerWindow = 1;

    // The document and its text, for each load that finished.
    private const int TrackedPerLoad = 2;

    // The surface and its WebView2 control.
    private const int TrackedPerWindowedSurface = 2;
    private const int WindowedChunkCount = 10;
    private const int WindowedBudgetChunks = 10;

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);
    // Browser teardown took up to 20 seconds with three hosts competing for the machine, so this only guards against a process that never exits.
    private static readonly TimeSpan ProcessExitTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RendererSettleTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerSurfaceLifetime").FullName;

    public MarkdownSurfaceLifetimeTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task ClosingATabWithADocument_EndsItsRenderer_AndClosingTheWindow_LeavesNothingReachable() => wpf.RunAsync(async () =>
    {
        var surfaces = new LifetimeSurfaces();
        var sources = new LifetimeTracker();
        var closedTab = new LifetimeTracker();
        var closedWindow = new LifetimeTracker();
        using var provider = LifetimeComposition.Build(folder, surfaces, new LifetimeDocumentReader(sources));
        LifetimeComposition.StartLikeTheApp(provider);

        await RunWindowAsync(provider, surfaces, closedWindow, window => CloseASecondTabWithADocumentAsync(window, surfaces, sources, closedTab));

        Assert.Equal(TrackedPerTab, closedTab.Count);
        Assert.Equal(TrackedPerWindow + TrackedPerTab, closedWindow.Count);
        await closedWindow.AssertCollectedAsync();
    });

    [Fact]
    public Task ClosingATabWhileItsWebViewStarts_LeavesNoRendererBehind_AndNothingReachable() => wpf.RunAsync(async () =>
    {
        var surfaces = new LifetimeSurfaces();
        var closedTab = new LifetimeTracker();
        var closedWindow = new LifetimeTracker();
        using var provider = LifetimeComposition.Build(folder, surfaces, new LifetimeDocumentReader(new LifetimeTracker()));
        LifetimeComposition.StartLikeTheApp(provider);

        await RunWindowAsync(provider, surfaces, closedWindow, window => CloseASecondTabWhileItStartsAsync(window, surfaces, closedTab));

        Assert.Equal(TrackedPerTab, closedTab.Count);
        await closedWindow.AssertCollectedAsync();
    });

    [Fact]
    public Task ASurfaceThatShowedAWindowedDocument_LeavesNothingReachableOnceDetached() => wpf.RunAsync(async () =>
    {
        var tracker = new LifetimeTracker();

        await ShowAWindowedDocumentThenDetachAsync(tracker);

        Assert.Equal(TrackedPerWindowedSurface, tracker.Count);
        await tracker.AssertCollectedAsync();
    });

    /// <summary>Kept out of the test body, so no local still holds the surface while its collection is checked.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task ShowAWindowedDocumentThenDetachAsync(LifetimeTracker tracker)
    {
        var appearance = new SurfaceAppearance(false, "Segoe UI", "Consolas", 16, System.Windows.Media.Colors.RoyalBlue, System.Windows.Media.Colors.White);
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, appearance);
        using var server = new WindowedChunkServer(host.Surface);
        var layout = WindowedTestChunks.Layout(WindowedChunkCount, WindowedBudgetChunks);
        await host.BeginWindowedAsync(WriteDocument(FirstFileName), false, layout).WaitAsync(LoadTimeout);
        await host.WaitUntilAsync(MarkdownSurfaceWindowedScripts.ChunkIsLoaded(0), "the first chunk");

        tracker.Track(host.Surface);
        tracker.Track(host.WebView);
        host.Surface.Detach();
    }

    /// <summary>Shows a document in a window's first tab, runs the scenario, then closes the window and waits for the browser to exit.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task RunWindowAsync(
        IServiceProvider provider,
        LifetimeSurfaces surfaces,
        LifetimeTracker closedWindow,
        Func<MainWindowViewModel, Task> scenario)
    {
        var environment = await provider.GetRequiredService<MarkdownSurfaceEnvironment>().GetAsync();
        var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();
        var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        var host = new LifetimeTabHost(window);
        try
        {
            await window.SelectedTab!.Document.OpenPathAsync(WriteDocument(FirstFileName)).WaitAsync(LoadTimeout);
            await scenario(window);
            closedWindow.Track(window);
            Track(closedWindow, Assert.Single(window.Tabs), Assert.Single(surfaces.Alive));
        }
        finally
        {
            // Closed even after a failed check, because the profile folder can only be deleted once the browser processes are gone.
            scope.Dispose();
            host.Dispose();
            await browserExited.Task.WaitAsync(ProcessExitTimeout);
        }
    }

    /// <summary>Kept out of the window scenario, so no local still holds the closed tab while its collection is checked.</summary>
    private async Task CloseASecondTabWithADocumentAsync(MainWindowViewModel window, LifetimeSurfaces surfaces, LifetimeTracker sources, LifetimeTracker closedTab)
    {
        using var renderer = await OpenASecondTabThenCloseItAsync(window, surfaces, closedTab);
        await renderer.WaitForExitAsync().WaitAsync(ProcessExitTimeout);
        await closedTab.AssertCollectedAsync();

        // Both loads finished while their tabs were open, so neither document's text may still be held.
        Assert.Equal(2 * TrackedPerLoad, sources.Count);
        await sources.AssertCollectedAsync();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<Process> OpenASecondTabThenCloseItAsync(MainWindowViewModel window, LifetimeSurfaces surfaces, LifetimeTracker closedTab)
    {
        var tab = window.AddTab();
        await tab.Document.OpenPathAsync(WriteDocument(SecondFileName)).WaitAsync(LoadTimeout);
        var surface = surfaces.Alive[^1];
        var control = WebViewOf(tab);
        var renderer = await RendererOfAsync(control);
        Track(closedTab, tab, surface);

        // Find and print preparation subscribe to the page and wait on it, so both are left in the state a reader leaves them.
        await surface.FindAsync(FindTerm);
        Assert.True(await surface.PreparePrintAsync(), "The page never confirmed print preparation.");

        window.CloseTabCommand.Execute(tab);
        return renderer;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task CloseASecondTabWhileItStartsAsync(MainWindowViewModel window, LifetimeSurfaces surfaces, LifetimeTracker closedTab)
    {
        var environment = WebViewOf(window.Tabs[0]).CoreWebView2.Environment;
        var renderers = RendererIds(environment);
        AddATabThenCloseItWhileItStarts(window, surfaces, closedTab);

        // A renderer the closed tab may have started has to go again and stay gone.
        var deadline = DateTime.UtcNow + ProcessExitTimeout;
        var settledSince = DateTime.UtcNow;
        while (DateTime.UtcNow - settledSince < RendererSettleTime)
        {
            Assert.True(DateTime.UtcNow < deadline, "A renderer process outlived the tab that was closed while starting.");
            await Task.Delay(PollInterval);
            if (!RendererIds(environment).SetEquals(renderers))
            {
                settledSince = DateTime.UtcNow;
            }
        }

        await closedTab.AssertCollectedAsync();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddATabThenCloseItWhileItStarts(MainWindowViewModel window, LifetimeSurfaces surfaces, LifetimeTracker closedTab)
    {
        var tab = window.AddTab();
        var control = WebViewOf(tab);

        // The forced layout pass starts the WebView2, and that start cannot finish until the dispatcher runs again.
        control.UpdateLayout();
        Assert.NotNull(PresentationSource.FromVisual(control));
        Assert.Null(control.CoreWebView2);
        Track(closedTab, tab, surfaces.Alive[^1]);

        window.CloseTabCommand.Execute(tab);
    }

    private static void Track(LifetimeTracker tracker, MainTab tab, MarkdownSurface surface)
    {
        tracker.Track(tab);
        tracker.Track(tab.Document);
        tracker.Track(tab.View);
        tracker.Track(WebViewOf(tab));
        tracker.Track(surface);
    }

    private static WebView2 WebViewOf(MainTab tab) => Assert.IsType<WebView2>(Assert.IsType<MainDocumentView>(tab.View).FindName(WebViewName));

    /// <summary>The renderer process showing the control's page, found through its main frame; a child of this test process's browser.</summary>
    private static async Task<Process> RendererOfAsync(WebView2 control)
    {
        var core = control.CoreWebView2;
        var processes = await core.Environment.GetProcessExtendedInfosAsync();
        var renderer = Assert.Single(
            processes,
            process => process.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && process.AssociatedFrameInfos.Any(frame => frame.FrameId == core.FrameId));
        var process = Process.GetProcessById(renderer.ProcessInfo.ProcessId);
        Assert.Equal(WebViewProcessName, process.ProcessName);
        return process;
    }

    private static HashSet<int> RendererIds(CoreWebView2Environment environment) =>
        [.. environment.GetProcessInfos().Where(process => process.Kind == CoreWebView2ProcessKind.Renderer).Select(process => process.ProcessId)];

    private string WriteDocument(string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, DocumentMarkdown);
        return path;
    }
}
