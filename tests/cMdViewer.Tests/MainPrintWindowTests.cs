using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;
using InfoBar = Wpf.Ui.Controls.InfoBar;
using ThemeMode = cMdViewer.Core.Settings.ThemeMode;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using UiButton = Wpf.Ui.Controls.Button;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace cMdViewer.Tests;

/// <summary>Builds the real print window from the real composition, lays it out unshown, and proves it binds cleanly and leaves nothing behind.</summary>
[Collection(WpfCollection.Name)]
public sealed class MainPrintWindowTests : IDisposable
{
    private const double LayoutWidth = 1100;
    private const double LayoutHeight = 760;

    // About as tall as the command bar of the reading view, which the header row matches.
    private const double CompactBarHeight = 32;
    private const string FileName = "big.md";
    private const string HeaderBarName = "HeaderBar";
    private const string StatusTextName = "StatusText";
    private const string ErrorBarName = "ErrorBar";
    private const string WebViewName = "WebView";
    private const string LoadingText = "Loading document…";
    private const string ViewFailureText = "The view could not start.";

    // The window, its view model, WebView2 control, surface and the surface wrapper.
    private const int TrackedPerPrintWindow = 5;

    // The document and its text.
    private const int TrackedPerLoad = 2;
    private const int DocumentParts = 20;
    private const int ParagraphChars = 2048;

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerPrintWindow").FullName;

    public MainPrintWindowTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Theory]
    [InlineData(ThemeMode.Light, ThemeMode.Dark)]
    [InlineData(ThemeMode.Dark, ThemeMode.Light)]
    public Task PrintWindow_LoadsAndLaysOutCleanly_InBothThemesAndAcrossALiveSwitch(ThemeMode initial, ThemeMode switchedTo) => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        var settings = provider.GetRequiredService<ISettingsService>();
        settings.Update(current => current with { Theme = initial });
        LifetimeComposition.StartLikeTheApp(provider);
        using var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainPrintWindow>();
        var viewModel = Assert.IsType<MainPrintViewModel>(window.DataContext);

        // The surface is never attached here, so the load parks waiting for the page; the loading state still binds.
        var run = viewModel.RunAsync(WriteDocument());
        try
        {
            await AssertCleanLayoutAsync(trace, initial, window);
            Assert.Equal(CompactBarHeight, Named<FrameworkElement>(window, HeaderBarName).ActualHeight);
            Assert.Equal(LoadingText, Named<TextBlock>(window, StatusTextName).Text);
            Assert.Equal("Cancel", Named<UiButton>(window, "CloseButton").Content);
            Assert.False(Named<InfoBar>(window, ErrorBarName).IsOpen);

            settings.Update(current => current with { Theme = switchedTo });
            await AssertCleanLayoutAsync(trace, switchedTo, window);

            viewModel.ReportViewFailure(ViewFailureText);
            await AssertCleanLayoutAsync(trace, switchedTo, window);
            var errorBar = Named<InfoBar>(window, ErrorBarName);
            Assert.True(errorBar.IsOpen);
            Assert.Equal(ViewFailureText, errorBar.Message);
            Assert.Equal("Close", Named<UiButton>(window, "CloseButton").Content);
        }
        finally
        {
            window.Close();
        }

        await run.WaitAsync(WaitTimeout);
        Assert.Empty(Application.Current.Windows);
        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task TheCloseButton_CancelsTheLoad_AndClosesTheWindow() => wpf.RunAsync(async () =>
    {
        using var provider = BuildProvider();
        LifetimeComposition.StartLikeTheApp(provider);
        using var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainPrintWindow>();
        var viewModel = Assert.IsType<MainPrintViewModel>(window.DataContext);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var run = viewModel.RunAsync(WriteDocument());
        await LayOutAsync(TemplateRoot(window));

        var button = Named<UiButton>(window, "CloseButton");
        Assert.Same(viewModel.CloseCommand, button.Command);
        viewModel.CloseCommand.Execute(null);
        await run.WaitAsync(WaitTimeout);

        Assert.True(closed);
        Assert.False(viewModel.HasError);
        Assert.Empty(Application.Current.Windows);
    });

    [Fact]
    public Task ClosingThePrintWindow_LeavesNothingOfItReachable() => wpf.RunAsync(async () =>
    {
        var surfaces = new LifetimeSurfaces();
        var spies = new MainPrintSpies();
        var closed = new LifetimeTracker();
        using var provider = MainPrintComposition.Build(folder, surfaces, new LifetimeDocumentReader(new LifetimeTracker()), spies);
        LifetimeComposition.StartLikeTheApp(provider);

        var run = await OpenAndCloseAPrintWindowAsync(provider, surfaces, spies, closed);
        await run.WaitAsync(WaitTimeout);

        Assert.Equal(TrackedPerPrintWindow, closed.Count);
        Assert.Empty(Application.Current.Windows);
        await closed.AssertCollectedAsync();
    });

    [Fact]
    public Task AFinishedRun_LetsGoOfTheDocumentText_WhileItsViewModelIsStillAlive() => wpf.RunAsync(async () =>
    {
        var sources = new LifetimeTracker();
        using var settings = new SettingsService(new InMemorySettingsStore(new AppSettings()));
        using var viewModel = new MainPrintViewModel(
            settings,
            new LifetimeDocumentReader(sources),
            new MarkdownDocumentRenderer(),
            new FakeMarkdownSurface(),
            new FakeThemeService());

        await viewModel.RunAsync(WriteDocument());

        Assert.False(viewModel.HasError);
        Assert.Equal(TrackedPerLoad, sources.Count);
        await sources.AssertCollectedAsync();
        GC.KeepAlive(viewModel);
    });

    /// <summary>Kept out of the test body, so no local of it still holds the closed window while its collection is checked.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<Task> OpenAndCloseAPrintWindowAsync(IServiceProvider provider, LifetimeSurfaces surfaces, MainPrintSpies spies, LifetimeTracker closed)
    {
        var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainPrintWindow>();
        var viewModel = Assert.IsType<MainPrintViewModel>(window.DataContext);

        // The surface is never attached, so the load parks waiting for its page until the window closes.
        var run = viewModel.RunAsync(WriteDocument());
        await LayOutAsync(TemplateRoot(window));
        closed.Track(window);
        closed.Track(viewModel);
        closed.Track(Named<WebView2>(window, WebViewName));
        closed.Track(Assert.Single(surfaces.Alive));
        closed.Track(Assert.Single(spies.Alive));
        var titleBar = Assert.Single(((Panel)window.Content).Children.OfType<TitleBar>());

        window.Close();

        // A shown window raises Unloaded on its content as it closes; WPF-UI's title bar only drops its static theme subscription then.
        titleBar.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        scope.Dispose();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return run;
    }

    private ServiceProvider BuildProvider() =>
        MainPrintComposition.Build(folder, new LifetimeSurfaces(), new LifetimeDocumentReader(new LifetimeTracker()), new MainPrintSpies());

    private string WriteDocument()
    {
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path, MainPrintDocuments.Parts(DocumentParts, ParagraphChars));
        return path;
    }

    private static T Named<T>(FrameworkElement scope, string name) => Assert.IsAssignableFrom<T>(scope.FindName(name));

    private static async Task AssertCleanLayoutAsync(XamlSmokeTraceCollector trace, ThemeMode mode, Window window)
    {
        var expected = mode == ThemeMode.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        Assert.Equal(expected, ApplicationThemeManager.GetAppTheme());
        var root = TemplateRoot(window);
        await LayOutAsync(root);
        Assert.True(root.ActualWidth > 0 && root.ActualHeight > 0, $"{window.GetType().Name} has no size after layout.");
        Assert.Empty(trace.Messages);
    }

    /// <summary>An unshown window stays Collapsed and refuses layout, so its template root is laid out instead.</summary>
    private static FrameworkElement TemplateRoot(Window window)
    {
        Assert.True(window.ApplyTemplate() || VisualTreeHelper.GetChildrenCount(window) > 0, $"{window.GetType().Name} has no template.");
        return Assert.IsAssignableFrom<FrameworkElement>(VisualTreeHelper.GetChild(window, 0));
    }

    private static async Task LayOutAsync(UIElement element)
    {
        element.Measure(new Size(LayoutWidth, LayoutHeight));
        element.Arrange(new Rect(0, 0, LayoutWidth, LayoutHeight));
        element.UpdateLayout();

        // Bindings and template work deferred by layout run before the trace is read.
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
    }
}
