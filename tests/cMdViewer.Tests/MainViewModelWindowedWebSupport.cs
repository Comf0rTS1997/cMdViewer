using System.Diagnostics;
using System.IO;
using System.Text.Json;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace cMdViewer.Tests;

/// <summary>The real composition with one tab whose WebView2 really starts in an unshown window, so the view model and the page can be driven together; use it on the WPF dispatcher thread.</summary>
internal sealed class WindowedWebSession : IAsyncDisposable
{
    public static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(120);

    private const string WebViewName = "WebView";
    private const double SettledTolerance = 1;
    private const int MaxLoggedMessageLength = 120;
    private const string FirstDocumentName = "first.md";
    private const string FirstDocumentMarkdown = "# First\n\nThe tab that stays open.\n";

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan SettleInterval = TimeSpan.FromMilliseconds(150);

    private readonly ServiceProvider provider;
    private readonly IServiceScope scope;
    private readonly LifetimeTabHost host;
    private readonly TaskCompletionSource browserExited;

    private WindowedWebSession(
        ServiceProvider provider,
        IServiceScope scope,
        LifetimeTabHost host,
        MainWindowViewModel window,
        LifetimeSurfaces surfaces,
        LifetimeTracker openedDocuments,
        TaskCompletionSource browserExited)
    {
        this.provider = provider;
        this.scope = scope;
        this.host = host;
        this.browserExited = browserExited;
        Window = window;
        Surfaces = surfaces;
        OpenedDocuments = openedDocuments;
    }

    public MainWindowViewModel Window { get; }

    /// <summary>The type and indexes of every message the page posted, for a failure to say what the page last did.</summary>
    public List<string> PageMessages { get; } = [];

    public LifetimeSurfaces Surfaces { get; }

    /// <summary>Weak references to every windowed document the view models opened.</summary>
    public LifetimeTracker OpenedDocuments { get; }

    /// <summary>The tab under test, which is the second one: the first stays open and keeps the browser, as it does for a reader who closes a tab.</summary>
    public MainTab Tab => Window.Tabs[^1];

    public MainViewModel ViewModel => Tab.Document;

    public MarkdownSurface Surface => Surfaces.Alive[^1];

    public WebView2 WebView => WebViewOf(Tab);

    public CoreWebView2 Core => WebView.CoreWebView2;

    public static async Task<WindowedWebSession> StartAsync(string folder, MainWindowedLoadPolicy policy)
    {
        var surfaces = new LifetimeSurfaces();
        var opened = new LifetimeTracker();
        var provider = LifetimeComposition.Build(folder, surfaces, new LifetimeDocumentReader(new LifetimeTracker()), services =>
        {
            services.AddSingleton(policy);
            services.AddSingleton<IMarkdownDocumentRenderer>(new TrackingWindowedRenderer(new MarkdownDocumentRenderer(), opened));
        });
        LifetimeComposition.StartLikeTheApp(provider);
        var environment = await provider.GetRequiredService<MarkdownSurfaceEnvironment>().GetAsync();
        var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();
        var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        var host = new LifetimeTabHost(window);

        // The first tab shows a document before the tab under test opens, as it does in the app; an empty one keeps the closed tab reachable.
        var first = Path.Combine(folder, FirstDocumentName);
        File.WriteAllText(first, FirstDocumentMarkdown);
        await window.Tabs[0].Document.OpenPathAsync(first).WaitAsync(LoadTimeout);
        window.AddTab();
        return new WindowedWebSession(provider, scope, host, window, surfaces, opened, browserExited);
    }

    public static WebView2 WebViewOf(MainTab tab) =>
        Assert.IsType<WebView2>(Assert.IsType<MainDocumentView>(tab.View).FindName(WebViewName));

    /// <summary>The renderer process showing the tab's page, found through its main frame.</summary>
    public async Task<Process> RendererOfAsync()
    {
        var core = Core;
        var processes = await core.Environment.GetProcessExtendedInfosAsync();
        var renderer = Assert.Single(
            processes,
            process => process.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && process.AssociatedFrameInfos.Any(frame => frame.FrameId == core.FrameId));
        return Process.GetProcessById(renderer.ProcessInfo.ProcessId);
    }

    /// <summary>Starts recording the page's messages once its WebView2 exists.</summary>
    public void RecordPageMessages() =>
        Core.WebMessageReceived += (_, e) => PageMessages.Add(Shorten(e.WebMessageAsJson));

    private static string Shorten(string json) => json.Length <= MaxLoggedMessageLength ? json : json[..MaxLoggedMessageLength];

    public async Task<JsonElement> EvaluateAsync(string script)
    {
        using var document = JsonDocument.Parse(await Core.ExecuteScriptAsync(script));
        return document.RootElement.Clone();
    }

    public Task WaitForScriptAsync(string script, string description, TimeSpan timeout) =>
        WaitUntilAsync(async () => (await EvaluateAsync(script)).ValueKind == JsonValueKind.True, description, timeout);

    public Task WaitUntilAsync(Func<bool> condition, string description, TimeSpan timeout) =>
        WaitUntilAsync(() => Task.FromResult(condition()), description, timeout);

    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}.");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>The viewport offset of the element once it stops moving, which the page's re-aiming and late layout have finished; null while it is not in the page.</summary>
    public async Task<double?> SettledTopAsync(string id, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        double? previous = null;
        while (true)
        {
            var top = await TopOfAsync(id);
            if (top is not null && previous is not null && Math.Abs(top.Value - previous.Value) < SettledTolerance)
            {
                return top;
            }

            Assert.True(DateTime.UtcNow < deadline, $"#{id} never stopped moving (last top {top}).");
            previous = top;
            await Task.Delay(SettleInterval);
        }
    }

    /// <summary>Lets the page finish re-aiming at the target it just jumped to, so a scroll the test makes next is not taken back by it.</summary>
    public async Task SettleAsync()
    {
        await EvaluateAsync(MarkdownSurfaceWindowedScripts.WatchFrames);
        await WaitForScriptAsync(MarkdownSurfaceWindowedScripts.FramesWatched, "the page to settle", LoadTimeout);
    }

    public async Task<double?> TopOfAsync(string id)
    {
        var top = await EvaluateAsync(MarkdownSurfaceWindowedScripts.TopOf(id));
        return top.ValueKind == JsonValueKind.Number ? top.GetDouble() : null;
    }

    public async ValueTask DisposeAsync()
    {
        // Closed even after a failed check, because the profile folder can only be deleted once the browser processes are gone.
        scope.Dispose();
        host.Dispose();
        await browserExited.Task.WaitAsync(LoadTimeout);
        provider.Dispose();
    }
}
