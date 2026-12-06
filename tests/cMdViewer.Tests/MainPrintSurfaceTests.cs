using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace cMdViewer.Tests;

/// <summary>The print view model and window over a live WebView2: the page ends with the whole document, and closing the window ends its renderer.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MainPrintSurfaceTests : IDisposable
{
    private const string FileName = "big.md";
    private const string WebViewName = "WebView";
    private const string WebViewProcessName = "msedgewebview2";

    // About 3 MB, which streams as many sections.
    private const int Parts = 1500;
    private const int ParagraphChars = 2048;
    private const string TailMarkdown = "\n```csharp\nvar last = 1;\n```\n\n$$x^2 + y^2 = z^2$$\n\n## The end\n\nThe final words.\n";
    private const string LastHeadingId = "the-end";
    private const string FinalWords = "The final words.";

    // The window, its view model, WebView2 control, surface and the surface wrapper.
    private const int TrackedPerPrintWindow = 5;

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(120);
    // Browser teardown took up to 20 seconds with three hosts competing for the machine, so this only guards against a process that never exits.
    private static readonly TimeSpan ProcessExitTimeout = TimeSpan.FromMinutes(2);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerPrintSurface").FullName;

    public MainPrintSurfaceTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task ARealSurface_EndsWithTheCompleteMultiChunkDocument_ThenPrintsOnce() => wpf.RunAsync(async () =>
    {
        var appearance = new SurfaceAppearance(false, "Segoe UI", "Consolas", 16, System.Windows.Media.Colors.RoyalBlue, System.Windows.Media.Colors.White);
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, appearance);
        using var settings = new SettingsService(new InMemorySettingsStore(new AppSettings()));
        var spy = new MainPrintSurfaceSpy(host.Surface, host.Surface.PreparePrintAsync);
        using var viewModel = new MainPrintViewModel(settings, new FakeDocumentReader(), new MarkdownDocumentRenderer(), spy, new FakeThemeService());
        var path = WriteDocument();
        var progress = new List<double>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(viewModel.Progress))
            {
                progress.Add(viewModel.Progress);
            }
        };

        await viewModel.RunAsync(path).WaitAsync(LoadTimeout);

        Assert.False(viewModel.HasError, viewModel.ErrorMessage);
        Assert.Equal(1, spy.PrintCalls);
        Assert.True(spy.PreparationConfirmed, "The page did not confirm that every lazy block was rendered in time.");
        Assert.Equal(MainPrintViewModel.PagePreparationTimeout, spy.PreparationTimeout);
        Assert.Equal(progress.Order(), progress);
        Assert.Equal(1.0, viewModel.Progress);
        Assert.Empty(host.ScriptFailures);
        var page = await host.EvaluateAsync(PageScripts.CompleteDocument(Parts, FinalWords));
        Assert.Equal(Parts + 1, page.GetProperty("headings").GetInt32());
        Assert.Equal(MainPrintDocuments.HeadingId(0), page.GetProperty("firstHeading").GetString());
        Assert.Equal(LastHeadingId, page.GetProperty("lastHeading").GetString());
        Assert.Equal(MainPrintDocuments.HeadingId(Parts - 1), page.GetProperty("lastPart").GetString());
        Assert.True(page.GetProperty("hasFinalWords").GetBoolean());
        Assert.Equal(1, page.GetProperty("highlightedCode").GetInt32());
        Assert.Equal(1, page.GetProperty("renderedMath").GetInt32());
    });

    [Fact]
    public Task ClosingThePrintWindow_EndsItsRenderer_AndLeavesNothingOfItReachable() => wpf.RunAsync(async () =>
    {
        var surfaces = new LifetimeSurfaces();
        var spies = new MainPrintSpies();
        var closed = new LifetimeTracker();
        using var provider = MainPrintComposition.Build(folder, surfaces, new FakeDocumentReader(), spies);
        LifetimeComposition.StartLikeTheApp(provider);
        var environment = await provider.GetRequiredService<MarkdownSurfaceEnvironment>().GetAsync();
        var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();

        // Closed even after a failed check, because the profile folder can only be deleted once the browser processes are gone.
        try
        {
            using var renderer = await PrintThenCloseTheWindowAsync(provider, surfaces, spies, closed);
            await renderer.WaitForExitAsync().WaitAsync(ProcessExitTimeout);
            Assert.Equal(TrackedPerPrintWindow, closed.Count);
            await closed.AssertCollectedAsync();
        }
        finally
        {
            await browserExited.Task.WaitAsync(ProcessExitTimeout);
        }
    });

    /// <summary>Kept out of the test body, so no local of it still holds the closed window while its collection is checked.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<Process> PrintThenCloseTheWindowAsync(IServiceProvider provider, LifetimeSurfaces surfaces, MainPrintSpies spies, LifetimeTracker closed)
    {
        var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainPrintWindow>();
        var viewModel = Assert.IsType<MainPrintViewModel>(window.DataContext);
        var control = Assert.IsType<WebView2>(window.FindName(WebViewName));
        var host = new MainPrintWebViewHost(control);
        try
        {
            await viewModel.RunAsync(WriteDocument()).WaitAsync(LoadTimeout);
            Assert.False(viewModel.HasError, viewModel.ErrorMessage);
            var spy = Assert.Single(spies.Alive);
            Assert.Equal(1, spy.PrintCalls);
            var renderer = await RendererOfAsync(control);
            closed.Track(window);
            closed.Track(viewModel);
            closed.Track(control);
            closed.Track(Assert.Single(surfaces.Alive));
            closed.Track(spy);
            return renderer;
        }
        finally
        {
            var titleBar = Assert.Single(((Panel)window.Content).Children.OfType<TitleBar>());
            window.Close();

            // A shown window raises Unloaded on its content as it closes; WPF-UI's title bar only drops its static theme subscription then.
            titleBar.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            host.Dispose();
            scope.Dispose();
        }
    }

    private string WriteDocument()
    {
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path, MainPrintDocuments.Parts(Parts, ParagraphChars) + TailMarkdown);
        return path;
    }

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
}

/// <summary>Page scripts for the print tests; each returns JSON-serializable facts about the live DOM.</summary>
internal static class PageScripts
{
    public static string CompleteDocument(int parts, string finalWords) => $$"""
        (() => {
            const headings = [...document.querySelectorAll('#doc h2')];
            return {
                headings: headings.length,
                firstHeading: headings[0]?.id ?? '',
                lastHeading: headings[headings.length - 1]?.id ?? '',
                lastPart: document.getElementById('part-{{parts - 1}}')?.id ?? '',
                hasFinalWords: document.getElementById('doc').textContent.includes('{{finalWords}}'),
                highlightedCode: document.querySelectorAll('.code-block code.hljs').length,
                renderedMath: document.querySelectorAll('.math.rendered').length,
            };
        })()
        """;
}

/// <summary>Hosts the print window's WebView2 in a native window that is never shown, which is what starts the window's own attach, since an unshown WPF window never connects its content to a presentation source.</summary>
internal sealed class MainPrintWebViewHost : IDisposable
{
    private const string HostWindowName = "cMdViewer print window test";
    private const int HostWidth = 1024;
    private const int HostHeight = 768;
    private const int OffScreenPosition = -32000;

    // Popup without WS_VISIBLE, kept off the taskbar and never activated.
    private const int PopupStyle = unchecked((int)0x80000000);
    private const int ToolWindowExtendedStyle = 0x00000080;
    private const int NoActivateExtendedStyle = 0x08000000;

    private readonly HwndSource window;

    public MainPrintWebViewHost(WebView2 control)
    {
        ((Panel)control.Parent).Children.Remove(control);
        window = new HwndSource(new HwndSourceParameters(HostWindowName)
        {
            Width = HostWidth,
            Height = HostHeight,
            PositionX = OffScreenPosition,
            PositionY = OffScreenPosition,
            WindowStyle = PopupStyle,
            ExtendedWindowStyle = ToolWindowExtendedStyle | NoActivateExtendedStyle,
        })
        {
            RootVisual = new Border { Child = control },
        };
    }

    public void Dispose()
    {
        window.RootVisual = null;
        window.Dispose();
    }
}
