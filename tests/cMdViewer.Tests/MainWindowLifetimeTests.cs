using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using cMdViewer.Core.Settings;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace cMdViewer.Tests;

/// <summary>Builds a main window with several tabs from the real composition, closes them, and proves nothing of them stays reachable.</summary>
[Collection(WpfCollection.Name)]
public sealed class MainWindowLifetimeTests : IDisposable
{
    private const double LayoutWidth = 1280;
    private const double LayoutHeight = 800;
    private const string DocumentMarkdown = "# Lifetime\n\nBody text.\n";
    private const string MissingFileName = "missing.md";
    private const string FindTerm = "Body";
    private const string WebViewName = "WebView";
    private const string FindPopupName = "FindPopup";
    private const string FindBoxName = "FindBox";
    private const int OpenedDocuments = 3;

    // A tab, its view model, view, WebView2 control, surface, find popup and find box; then the window and its view model.
    private const int TrackedPerTab = 7;
    private const int TrackedPerWindow = 2;
    private const int ClosedTabs = 2;

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerLifetime").FullName;

    public MainWindowLifetimeTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task ClosingTabs_AndThenTheWindow_LeavesNothingOfThemReachable() => wpf.RunAsync(async () =>
    {
        var surfaces = new LifetimeSurfaces();
        var closedTabs = new LifetimeTracker();
        var closedWindow = new LifetimeTracker();
        using var provider = LifetimeComposition.Build(folder, surfaces, new LifetimeDocumentReader(new LifetimeTracker()));
        LifetimeComposition.StartLikeTheApp(provider);
        var manager = provider.GetRequiredService<MainWindowManager>();

        // The singletons stay alive throughout, so none of them may hold on to a closed tab or window.
        var loads = await OpenTabsThenCloseTwoAsync(provider, surfaces, closedTabs);
        Assert.Equal(ClosedTabs * TrackedPerTab, closedTabs.Count);
        await closedTabs.AssertCollectedAsync();

        await CloseTheWindowAsync(surfaces, closedWindow);
        await loads.WaitAsync(WaitTimeout);
        Assert.Equal(TrackedPerWindow + ((OpenedDocuments - ClosedTabs) * TrackedPerTab), closedWindow.Count);
        Assert.Empty(manager.Windows);
        Assert.Empty(Application.Current.Windows);
        await closedWindow.AssertCollectedAsync();
    });

    /// <summary>Kept out of the test body, so no local of the test still holds a closed tab; the window stays open.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<Task> OpenTabsThenCloseTwoAsync(IServiceProvider provider, LifetimeSurfaces surfaces, LifetimeTracker closedTabs)
    {
        var manager = provider.GetRequiredService<MainWindowManager>();
        provider.GetRequiredService<ISettingsService>().Update(current => current with { OpenMode = OpenMode.NewTab });
        var paths = Enumerable.Range(1, OpenedDocuments).Select(number => WriteDocument($"document-{number}.md")).ToList();

        // The surfaces are never attached, so each load parks waiting for its page until its tab closes.
        var loads = manager.StartAsync(paths);
        var window = Assert.Single(manager.Windows);
        var view = Assert.Single(Application.Current.Windows.OfType<MainWindow>());
        await WaitUntilAsync(() => window.Tabs.Count == OpenedDocuments && window.Tabs.All(tab => tab.Document.HasDocument));
        var root = TemplateRoot(view);
        await LayOutAsync(root);

        // Surfaces are created in tab order, so the first and last belong to the tabs closed below.
        var background = window.Tabs[0];
        var selected = Assert.IsType<MainTab>(window.SelectedTab);
        Track(closedTabs, background, surfaces.Alive[0]);
        Track(closedTabs, selected, surfaces.Alive[^1]);
        await UseFindAndErrorBarsAsync(selected, view, root);

        window.CloseTabCommand.Execute(background);
        await LayOutAsync(root);
        window.CloseTabCommand.Execute(null);
        await LayOutAsync(root);
        Assert.Single(window.Tabs);
        return loads;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task CloseTheWindowAsync(LifetimeSurfaces surfaces, LifetimeTracker closedWindow)
    {
        var view = Assert.Single(Application.Current.Windows.OfType<MainWindow>());
        var window = Assert.IsType<MainWindowViewModel>(view.DataContext);
        closedWindow.Track(view);
        closedWindow.Track(window);
        Track(closedWindow, Assert.Single(window.Tabs), Assert.Single(surfaces.Alive));
        var titleBar = Assert.Single(((Panel)view.Content).Children.OfType<TitleBar>());
        view.Close();

        // A shown window raises Unloaded on its content as it closes; WPF-UI's title bar only drops its static theme subscription then.
        titleBar.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void Track(LifetimeTracker tracker, MainTab tab, object surface)
    {
        var view = Assert.IsType<MainDocumentView>(tab.View);
        tracker.Track(tab);
        tracker.Track(tab.Document);
        tracker.Track(view);
        tracker.Track(Assert.IsType<WebView2>(view.FindName(WebViewName)));
        tracker.Track(surface);
        tracker.Track(Assert.IsType<MainFindPopup>(view.FindName(FindPopupName)));
        tracker.Track(Assert.IsAssignableFrom<TextBox>(view.FindName(FindBoxName)));
    }

    /// <summary>The find box takes the window's focus and the error bar is watched by the view, the two hooks beyond its bindings.</summary>
    private async Task UseFindAndErrorBarsAsync(MainTab tab, MainWindow window, FrameworkElement root)
    {
        var document = tab.Document;
        document.ShowFindCommand.Execute(null);
        document.FindText = FindTerm;
        document.OpenRecentCommand.Execute(Path.Combine(folder, MissingFileName));
        await LayOutAsync(root);
        Assert.True(document.HasError);
        FocusTheFindBox(Assert.IsType<MainDocumentView>(tab.View), window);
    }

    /// <summary>The popup cannot open in an unshown window, so this plays what an open one does: it learns its window and the window's logical focus lands in its box.</summary>
    private static void FocusTheFindBox(MainDocumentView view, MainWindow window)
    {
        var popup = Assert.IsType<MainFindPopup>(view.FindName(FindPopupName));
        var box = Assert.IsAssignableFrom<TextBox>(view.FindName(FindBoxName));
        popup.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        FocusManager.SetFocusedElement(window, box);
        Assert.Same(box, FocusManager.GetFocusedElement(window));
    }

    private string WriteDocument(string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, DocumentMarkdown);
        return path;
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
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the tabs.");
            await Task.Delay(PollInterval);
        }
    }
}
