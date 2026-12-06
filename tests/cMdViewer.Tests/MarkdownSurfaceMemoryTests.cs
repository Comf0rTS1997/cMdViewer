using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace cMdViewer.Tests;

/// <summary>A tab that is not shown lets WebView2 trim its renderer, without losing its load, place, find or print.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceMemoryTests : IDisposable
{
    private const string WebViewName = "WebView";
    private const string SmallFileName = "small.md";
    private const string LongFileName = "long.md";
    private const string FindTerm = "zebra";
    private const int LongDocumentParts = 400;
    private const string TargetHeadingId = "part-300";
    private const string ScrollPosition = "window.scrollY";
    private const string SectionHeadingCount = "document.querySelectorAll('#doc h2').length";
    private const string SmallMarkdown = "# Small\n\nA short page.\n";
    private const double PositionTolerance = 1;
    private const int SteadySamples = 5;

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerMemory").FullName;

    public MarkdownSurfaceMemoryTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task HiddenTab_RunsAtLowMemory_LoadsInTheBackground_AndKeepsItsPlaceFindAndPrintWhenShownAgain() => wpf.RunAsync(async () =>
    {
        var surfaces = new LifetimeSurfaces();
        using var provider = LifetimeComposition.Build(folder, surfaces, new LifetimeDocumentReader(new LifetimeTracker()));
        LifetimeComposition.StartLikeTheApp(provider);
        var environment = await provider.GetRequiredService<MarkdownSurfaceEnvironment>().GetAsync();
        var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();
        var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        var host = new LifetimeTabHost(window);
        try
        {
            var background = window.Tabs[0];
            await background.Document.OpenPathAsync(WriteSmallDocument()).WaitAsync(LoadTimeout);
            var surface = Assert.Single(surfaces.Alive);
            var core = CoreOf(background);
            Assert.Equal(CoreWebView2MemoryUsageTargetLevel.Normal, core.MemoryUsageTargetLevel);

            var front = window.AddTab();
            await WaitUntilAsync(() => core.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Low, "the hidden tab to drop to low memory");

            // The page's scripts keep running at the low target, so a document still streams into the hidden tab.
            await background.Document.OpenPathAsync(WriteLongDocument()).WaitAsync(LoadTimeout);
            Assert.Equal(LongDocumentParts, (await EvaluateAsync(core, SectionHeadingCount)).GetInt32());

            window.SelectedTab = background;
            await WaitUntilAsync(() => core.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Normal, "the shown tab to return to normal memory");
            surface.ScrollToHeading(TargetHeadingId);
            var position = await SteadyPositionAsync(core);
            Assert.True(position > 0, "The page never scrolled to the heading.");

            window.SelectedTab = front;
            await WaitUntilAsync(() => core.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Low, "the tab to drop to low memory again");
            window.SelectedTab = background;
            await WaitUntilAsync(() => core.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Normal, "the tab to return to normal memory again");
            Assert.InRange(await SteadyPositionAsync(core), position - PositionTolerance, position + PositionTolerance);

            await surface.FindAsync(FindTerm);
            await WaitUntilAsync(() => core.Find.MatchCount == LongDocumentParts, "every find match");
            surface.StopFind();
            Assert.True(await surface.PreparePrintAsync(), "The page never confirmed print preparation.");
        }
        finally
        {
            // Closed even after a failed check, because the profile folder can only be deleted once the browser processes are gone.
            scope.Dispose();
            host.Dispose();
            await browserExited.Task.WaitAsync(LoadTimeout);
        }
    });

    private static CoreWebView2 CoreOf(MainTab tab) => Assert.IsType<WebView2>(Assert.IsType<MainDocumentView>(tab.View).FindName(WebViewName)).CoreWebView2;

    private static async Task<JsonElement> EvaluateAsync(CoreWebView2 core, string script)
    {
        using var document = JsonDocument.Parse(await core.ExecuteScriptAsync(script));
        return document.RootElement.Clone();
    }

    /// <summary>Samples the scroll offset until it holds still, so a smooth scroll or late layout has finished.</summary>
    private static async Task<double> SteadyPositionAsync(CoreWebView2 core)
    {
        var deadline = DateTime.UtcNow + LoadTimeout;
        var previous = double.NaN;
        var steady = 0;
        while (steady < SteadySamples)
        {
            Assert.True(DateTime.UtcNow < deadline, "The scroll position never settled.");
            await Task.Delay(PollInterval);
            var current = (await EvaluateAsync(core, ScrollPosition)).GetDouble();
            steady = Math.Abs(current - previous) < PositionTolerance ? steady + 1 : 0;
            previous = current;
        }

        return previous;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + LoadTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}.");
            await Task.Delay(PollInterval);
        }
    }

    private string WriteSmallDocument()
    {
        var path = Path.Combine(folder, SmallFileName);
        File.WriteAllText(path, SmallMarkdown);
        return path;
    }

    private string WriteLongDocument()
    {
        var builder = new StringBuilder("# Long\n\n");
        for (var part = 0; part < LongDocumentParts; part++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"## Part {part}\n\nA {FindTerm} grazes in paragraph {part}, long enough to wrap across the reading column more than once.\n\n");
        }

        var path = Path.Combine(folder, LongFileName);
        File.WriteAllText(path, builder.ToString());
        return path;
    }
}
