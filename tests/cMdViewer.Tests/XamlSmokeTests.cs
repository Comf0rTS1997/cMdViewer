using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using cMdViewer.Core.Editing;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Wpf;
using Wpf.Ui.Appearance;
using CardExpander = Wpf.Ui.Controls.CardExpander;
using DropDownButton = Wpf.Ui.Controls.DropDownButton;
using HyperlinkButton = Wpf.Ui.Controls.HyperlinkButton;
using ThemeMode = cMdViewer.Core.Settings.ThemeMode;
using UiButton = Wpf.Ui.Controls.Button;

namespace cMdViewer.Tests;

/// <summary>Builds the real windows from the real composition, lays them out unshown, and fails on any binding or resource error.</summary>
[Collection(WpfCollection.Name)]
public sealed class XamlSmokeTests : IDisposable
{
    private const double LayoutWidth = 1280;
    private const double LayoutHeight = 800;
    private const string SandboxParent = @"Software\cMdViewerTests";
    private const string ExecutablePath = @"C:\Tools\cMdViewer\cMdViewer.exe";
    private const string IconPath = @"C:\Tools\cMdViewer\Assets\MarkdownFile.ico";
    private const string SettingsFileName = "settings.json";
    private const string WebViewFolderName = "WebView2";
    private const string MissingProperty = "PropertyThatDoesNotExist";
    private const string DocumentMarkdown = "# Smoke\n\nBody text.\n";
    private const string OutlineListName = "OutlineList";
    private const string WebViewName = "WebView";
    private const string TabStripName = "TabStrip";
    private const string TabHostName = "TabHost";
    private const string UntitledHeadingText = "(untitled)";
    private const string CommandBarName = "CommandBar";
    private const string DocumentAreaName = "DocumentArea";
    private const string BodyAreaName = "BodyArea";
    private const string FindPopupName = "FindPopup";
    private const string FindBoxName = "FindBox";
    private const string FindStatusName = "FindStatusText";
    private const string FindStatusPath = "FindStatus";
    private const string FindBoxAutomationName = "Find in document";
    private const string WebViewCategory = "WebView";
    private const string RecentFilesHeader = "Recent files";

    // About as tall as the Windows 11 Notepad command row; the tab strip and the find card match it.
    private const double CompactBarHeight = 32;

    // The find box is taller than the bars: a 32 pixel box and button row, its padding and its border.
    private const double FindCardHeight = 40;

    // Layout rounds to whole device pixels, so positions are compared with a little room.
    private const double LayoutTolerance = 1;

    private const string FindTerm = "zebra";
    private const string MissingTerm = "no-such-animal";
    private const string FindMarkdown = "# Find\n\nOne zebra here.\n\nA second zebra there.\n\nA third zebra at the end.\n";
    private const string FirstOfThree = "1 of 3";
    private const string SecondOfThree = "2 of 3";
    private const string NoResults = "No results";

    // A top-level heading, a nested one and an empty one cover both outline styles and the untitled fallback.
    private static readonly MarkdownHeading[] OutlineHeadings =
    [
        new(1, "Smoke", "smoke"),
        new(3, "Nested detail", "nested-detail"),
        new(2, " ", "untitled"),
    ];

    private static readonly string[] FindButtonNames = ["Previous match", "Next match", "Close find"];

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerSmoke").FullName;
    private readonly string sandboxRoot = $@"{SandboxParent}\{Guid.NewGuid():N}";

    public XamlSmokeTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Fixture_NeverCreatesTheRealApp()
    {
        // The real App queues its startup (single instance, registry sync, shown window) for the first dispatcher pump.
        var application = await wpf.RunAsync(() => Application.Current);

        Assert.IsNotType<App>(application);
    }

    [Fact]
    public void Composition_ValidatesEveryRegistrationOnBuild()
    {
        // Validation only builds call sites, so nothing machine-bound (settings file, registry, WebView2) is created.
        var provider = AppComposition.Build();

        Assert.IsType<ServiceProvider>(provider);
        ((IDisposable)provider).Dispose();
    }

    [Fact]
    public Task TraceCollector_CatchesABrokenBinding() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        var text = new TextBlock { DataContext = new object() };
        text.SetBinding(TextBlock.TextProperty, new Binding(MissingProperty));

        await LayOutAsync(text);

        Assert.Contains(trace.Messages, message => message.Contains(MissingProperty, StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(ThemeMode.Light, ThemeMode.Dark)]
    [InlineData(ThemeMode.Dark, ThemeMode.Light)]
    public Task Windows_LoadAndLayOutCleanly_InBothThemesAndAcrossALiveSwitch(ThemeMode initial, ThemeMode switchedTo) => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        var settings = provider.GetRequiredService<ISettingsService>();
        settings.Update(current => current.WithRecentFile(WriteDocument("recent-one.md")).WithRecentFile(WriteDocument("recent-two.md")) with { Theme = initial });
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        using var scope = provider.CreateScope();
        var settingsWindow = scope.ServiceProvider.GetRequiredService<SettingsWindow>();
        var aboutWindow = scope.ServiceProvider.GetRequiredService<AboutWindow>();
        var document = SelectedDocument(main.ViewModel);
        Task? opening = null;
        try
        {
            Assert.Same(main.ViewModel, main.Window.DataContext);
            Assert.Same(document, Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View).DataContext);
            Assert.IsType<SettingsViewModel>(settingsWindow.DataContext);
            Assert.IsType<AboutViewModel>(aboutWindow.DataContext);
            Assert.True(document.HasRecentFiles);

            await AssertCleanLayoutAsync(trace, initial, main.Window, settingsWindow, aboutWindow);

            settings.Update(current => current with { Theme = switchedTo });
            await AssertCleanLayoutAsync(trace, switchedTo, main.Window, settingsWindow, aboutWindow);

            // The reading surface is never attached here, so the load parks waiting for the page; the document state still binds.
            opening = document.OpenPathAsync(WriteDocument("open.md"));
            await WaitUntilAsync(() => document.HasDocument);
            await AssertCleanLayoutAsync(trace, switchedTo, main.Window, settingsWindow, aboutWindow);
        }
        finally
        {
            aboutWindow.Close();
            settingsWindow.Close();
            main.Window.Close();
        }

        if (opening is not null)
        {
            await opening.WaitAsync(WaitTimeout);
        }

        Assert.Empty(Application.Current.Windows);
        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task MainDocumentView_OutlineAndRecentItemTemplates_InstantiateAndBindCleanly() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        var recent = WriteDocument("recent-one.md");
        provider.GetRequiredService<ISettingsService>().Update(current => current.WithRecentFile(recent));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        Task? opening = null;
        try
        {
            opening = document.OpenPathAsync(WriteDocument("open.md"));
            await WaitUntilAsync(() => document.HasDocument);
            foreach (var heading in OutlineHeadings)
            {
                document.Outline.Add(new OutlineItem(heading));
            }

            var root = TemplateRoot(main.Window);
            await LayOutAsync(root);
            AssertOutlineItemsRealized(view);

            var menu = RecentMenu(view);
            await LayOutAsync(menu);

            // A submenu's items only exist while it is open, so what is checked is what the submenu is given to show.
            var recents = MenuEntry(menu, RecentFilesHeader);
            var entry = Assert.Single(recents.Items.Cast<RecentFileItem>(), file => file.Path == recent);
            Assert.Same(document.OpenRecentCommand, entry.OpenCommand);
            Assert.Equal(Path.GetFileName(recent), entry.Name);
            Assert.Equal(folder, entry.Folder);
        }
        finally
        {
            main.Window.Close();
        }

        if (opening is not null)
        {
            await opening.WaitAsync(WaitTimeout);
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task MainWindow_InTabMode_ShowsEveryTabAndOnlyTheSelectedView_AndClosingATabDisposesItsScope() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        provider.GetRequiredService<ISettingsService>().Update(current => current with { OpenMode = OpenMode.NewTab });
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var window = main.ViewModel;
        var first = window.SelectedTab!;
        Task? opening = null;
        try
        {
            opening = first.Document.OpenPathAsync(WriteDocument("first.md"));
            await WaitUntilAsync(() => first.Document.HasDocument);
            var second = window.AddTab();
            var third = window.AddTab();
            window.SelectedTab = second;
            var root = TemplateRoot(main.Window);
            await LayOutAsync(root);

            var strip = Assert.IsAssignableFrom<TabControl>(main.Window.FindName(TabStripName));
            Assert.Equal(Visibility.Visible, strip.Visibility);
            Assert.Same(second, strip.SelectedItem);
            AssertTabHeadersRealized(strip, window);
            AssertOnlySelectedViewShown(main.Window, window);

            var views = window.Tabs.Select(tab => tab.View).ToList();
            window.NextTabCommand.Execute(null);
            await LayOutAsync(root);
            Assert.Same(third, strip.SelectedItem);
            AssertOnlySelectedViewShown(main.Window, window);
            Assert.Equal(views, window.Tabs.Select(tab => tab.View));

            var closedView = Assert.IsType<MainDocumentView>(first.View);
            var closedWebView = Assert.IsType<WebView2>(closedView.FindName(WebViewName));
            window.CloseTabCommand.Execute(first);
            await LayOutAsync(root);
            Assert.DoesNotContain(first, window.Tabs);
            Assert.Null(TabHost(main.Window).ItemContainerGenerator.ContainerFromItem(first));
            Assert.Null(strip.ItemContainerGenerator.ContainerFromItem(first));

            // The tab scope disposed its view model and its view, which released the WebView2 control.
            Assert.Throws<ObjectDisposedException>(() => first.Document.Initialize());
            Assert.Throws<ObjectDisposedException>(() => closedWebView.CoreWebView2);
            await opening.WaitAsync(WaitTimeout);
            AssertTabHeadersRealized(strip, window);
        }
        finally
        {
            main.Window.Close();
        }

        if (opening is not null)
        {
            await opening.WaitAsync(WaitTimeout);
        }

        Assert.Empty(Application.Current.Windows);
        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task MainWindow_InWindowMode_HidesTheStripForOneTab() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        try
        {
            var root = TemplateRoot(main.Window);
            await LayOutAsync(root);
            var strip = Assert.IsAssignableFrom<TabControl>(main.Window.FindName(TabStripName));
            Assert.Equal(Visibility.Collapsed, strip.Visibility);

            main.ViewModel.AddTab();
            await LayOutAsync(root);
            Assert.Equal(Visibility.Visible, strip.Visibility);
            AssertOnlySelectedViewShown(main.Window, main.ViewModel);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task MainWindow_KeyBindings_ReachTheSelectedDocumentAndTheWindow() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        try
        {
            main.ViewModel.AddTab();
            await LayOutAsync(TemplateRoot(main.Window));
            var window = main.ViewModel;
            var document = SelectedDocument(window);

            Assert.All(main.Window.InputBindings.OfType<KeyBinding>(), binding => Assert.NotNull(binding.Command));
            Assert.Same(document.OpenFileCommand, CommandFor(main.Window, Key.O, ModifierKeys.Control));
            Assert.Same(document.ReloadCommand, CommandFor(main.Window, Key.F5, ModifierKeys.None));
            Assert.Same(window.CloseTabCommand, CommandFor(main.Window, Key.W, ModifierKeys.Control));
            Assert.Same(window.NextTabCommand, CommandFor(main.Window, Key.Tab, ModifierKeys.Control));
            Assert.Same(window.NextTabCommand, CommandFor(main.Window, Key.PageDown, ModifierKeys.Control));
            Assert.Same(window.PreviousTabCommand, CommandFor(main.Window, Key.Tab, ModifierKeys.Control | ModifierKeys.Shift));
            Assert.Same(window.PreviousTabCommand, CommandFor(main.Window, Key.PageUp, ModifierKeys.Control));

            // Document shortcuts follow the selection to the other tab.
            window.PreviousTabCommand.Execute(null);
            await LayOutAsync(TemplateRoot(main.Window));
            Assert.Same(SelectedDocument(window).OpenFileCommand, CommandFor(main.Window, Key.O, ModifierKeys.Control));
            Assert.NotSame(document.OpenFileCommand, CommandFor(main.Window, Key.O, ModifierKeys.Control));
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task WindowManager_RoutesRecentAndDroppedOpensFromATab_ThroughTheRealComposition() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddSingleton<IMainWindowFactory, UnshownMainWindowFactory>());
        StartLikeTheApp(provider);
        var settings = provider.GetRequiredService<ISettingsService>();
        var manager = provider.GetRequiredService<MainWindowManager>();
        var first = WriteDocument("first.md");
        var recent = WriteDocument("recent.md");
        var dropped = WriteDocument("dropped.md");
        var loads = new List<Task>();
        try
        {
            loads.Add(manager.StartAsync([first]));
            var origin = Assert.Single(manager.Windows);
            await WaitUntilAsync(() => SelectedDocument(origin).HasDocument);

            // Window mode: a recent file from a tab that shows a document opens a new window.
            SelectedDocument(origin).OpenRecentCommand.Execute(recent);
            Assert.Equal(2, manager.Windows.Count);
            Assert.True(SelectedDocument(manager.Windows[1]).Shows(recent));

            // Tab mode: a drop on the first window opens a tab there.
            settings.Update(current => current with { OpenMode = OpenMode.NewTab });
            loads.Add(SelectedDocument(origin).OpenDroppedAsync([dropped]));
            Assert.Equal(2, origin.Tabs.Count);
            Assert.True(SelectedDocument(origin).Shows(dropped));

            // A forwarded launch of a file already shown selects its tab rather than opening it again.
            loads.Add(manager.OpenAsync([first], null));
            Assert.Same(origin.Tabs[0], origin.SelectedTab);
            Assert.Equal(2, manager.Windows.Count);
        }
        finally
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToList())
            {
                window.Close();
            }
        }

        await Task.WhenAll(loads).WaitAsync(WaitTimeout);
        Assert.Empty(manager.Windows);
        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task MainDocumentView_HasCompactBars_AndAFindBoxThatFloatsOnlyOnScreen_ReservingThePageEndWhileAsked() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        var surfaces = new List<MarkdownSurface>();
        using var provider = BuildProvider(services => RecordSurfaces(services, surfaces));
        provider.GetRequiredService<ISettingsService>().Update(current => current with { OpenMode = OpenMode.NewTab });
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var window = main.ViewModel;
        var first = window.SelectedTab!;
        var view = Assert.IsType<MainDocumentView>(first.View);
        try
        {
            var second = window.AddTab();
            window.SelectedTab = first;
            var root = TemplateRoot(main.Window);
            await LayOutAsync(root);
            var strip = Assert.IsAssignableFrom<TabControl>(main.Window.FindName(TabStripName));
            Assert.Equal(CompactBarHeight, Named<FrameworkElement>(view, CommandBarName).ActualHeight);
            Assert.Equal(CompactBarHeight, Assert.IsType<TabItem>(strip.ItemContainerGenerator.ContainerFromItem(first)).ActualHeight);

            var popup = Named<MainFindPopup>(view, FindPopupName);
            Assert.Same(view.FindName(BodyAreaName), popup.PlacementTarget);
            Assert.Equal(PlacementMode.Center, popup.Placement);
            Assert.True(popup.AllowsTransparency, "The card's rounded corners and shadow need a transparent popup.");
            Assert.True(popup.StaysOpen, "Clicking the page must not close the find box.");
            var card = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
            await LayOutAtContentSizeAsync(card);
            Assert.Equal(FindCardHeight, card.ActualHeight);
            AssertFindCardWired(view, first.Document);

            // Ctrl+F asks for the box; a window that is not on screen keeps its popup closed all the same.
            var surface = surfaces[0];
            CommandFor(main.Window, Key.F, ModifierKeys.Control)!.Execute(null);
            Assert.True(popup.IsRequested);
            Assert.False(popup.IsOpen);
            Assert.Equal(popup.BottomOffset + card.Margin.Bottom + card.ActualHeight, surface.BottomInset);

            // Find is per tab, so the other tab neither shows a box nor reserves room for one.
            Assert.False(Named<MainFindPopup>(Assert.IsType<MainDocumentView>(second.View), FindPopupName).IsRequested);
            Assert.Equal(0, surfaces[1].BottomInset);

            CommandFor(main.Window, Key.Escape, ModifierKeys.None)!.Execute(null);
            Assert.False(popup.IsRequested);
            Assert.Equal(0, surface.BottomInset);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    [Trait("Category", WebViewCategory)]
    public Task FindBox_DrivesTheLivePageFromItsKeys_AndPadsThePageEndOnlyWhileOpen() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        var surfaces = new List<MarkdownSurface>();
        var provider = BuildProvider(services => RecordSurfaces(services, surfaces));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        var box = Named<TextBox>(view, FindBoxName);
        var status = Named<TextBlock>(view, FindStatusName);
        Task browserExited = Task.CompletedTask;
        try
        {
            // The tab's own reading surface goes into a hidden WebView2, since an unshown window never starts the view's.
            await using var page = await MarkdownSurfaceTestHost.AttachAsync(Assert.Single(surfaces));
            browserExited = WatchBrowserExit(page);
            await document.OpenPathAsync(WriteDocument("find.md", FindMarkdown)).WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
            var basePadding = (await page.EvaluateAsync(MarkdownSurfaceTestScripts.DocPaddingBottom)).GetDouble();

            CommandFor(main.Window, Key.F, ModifierKeys.Control)!.Execute(null);
            box.Text = FindTerm;
            await WaitUntilAsync(() => status.Text == FirstOfThree);
            await page.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding + Surface(surfaces).BottomInset), "the page end to make room for the box");
            Assert.True(Surface(surfaces).BottomInset > 0, "The open find box reserves nothing at the end of the page.");

            CommandFor(box, Key.Enter, ModifierKeys.None)!.Execute(null);
            await WaitUntilAsync(() => status.Text == SecondOfThree);
            CommandFor(box, Key.Enter, ModifierKeys.Shift)!.Execute(null);
            await WaitUntilAsync(() => status.Text == FirstOfThree);
            box.Text = MissingTerm;
            await WaitUntilAsync(() => status.Text == NoResults);

            CommandFor(box, Key.Escape, ModifierKeys.None)!.Execute(null);
            Assert.False(document.IsFindOpen);
            Assert.Equal(string.Empty, status.Text);
            await page.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding), "the page end to shrink back");
        }
        finally
        {
            main.Window.Close();
            provider.Dispose();
        }

        await browserExited.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        Assert.Empty(trace.Messages);
    });

    private static MainViewModel SelectedDocument(MainWindowViewModel window) => Assert.IsType<MainTab>(window.SelectedTab).Document;

    private static ICommand? CommandFor(UIElement element, Key key, ModifierKeys modifiers) =>
        Assert.Single(element.InputBindings.OfType<KeyBinding>(), binding => binding.Key == key && binding.Modifiers == modifiers).Command;

    private static T Named<T>(FrameworkElement scope, string name) => Assert.IsAssignableFrom<T>(scope.FindName(name));

    private static MarkdownSurface Surface(List<MarkdownSurface> surfaces) => Assert.Single(surfaces);

    /// <summary>Records every reading surface the composition builds, one per tab, in the order the tabs are made.</summary>
    private static void RecordSurfaces(IServiceCollection services, List<MarkdownSurface> surfaces) =>
        services.AddScoped(provider =>
        {
            var surface = new MarkdownSurface(provider.GetRequiredService<MarkdownSurfaceEnvironment>());
            surfaces.Add(surface);
            return surface;
        });

    /// <summary>The profile folder can only be deleted once the browser that the page started has gone.</summary>
    private static Task WatchBrowserExit(MarkdownSurfaceTestHost page)
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.WebView.CoreWebView2.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
        return exited.Task;
    }

    private static void AssertFindCardWired(MainDocumentView view, MainViewModel document)
    {
        var box = Named<TextBox>(view, FindBoxName);
        Assert.Equal(FindBoxAutomationName, AutomationProperties.GetName(box));
        Assert.Same(document.FindNextCommand, CommandFor(box, Key.Enter, ModifierKeys.None));
        Assert.Same(document.FindPreviousCommand, CommandFor(box, Key.Enter, ModifierKeys.Shift));
        Assert.Same(document.CloseFindCommand, CommandFor(box, Key.Escape, ModifierKeys.None));

        var status = Named<TextBlock>(view, FindStatusName);
        Assert.Equal(FindStatusPath, BindingOperations.GetBinding(status, TextBlock.TextProperty)?.Path.Path);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));

        // The box's template has a clear button of its own, so only the card's buttons are compared.
        var buttons = Descendants<UiButton>(Named<MainFindPopup>(view, FindPopupName).Child).Where(button => button.TemplatedParent is null).ToList();
        Assert.Equal(FindButtonNames, buttons.Select(AutomationProperties.GetName));
        Assert.Equal(new ICommand[] { document.FindPreviousCommand, document.FindNextCommand, document.CloseFindCommand }, buttons.Select(button => button.Command));
    }

    private static void AssertTabHeadersRealized(TabControl strip, MainWindowViewModel window)
    {
        foreach (var tab in window.Tabs)
        {
            var header = Assert.IsType<TabItem>(strip.ItemContainerGenerator.ContainerFromItem(tab));
            Assert.Equal(tab.IsSelected, header.IsSelected);
            Assert.Contains(Descendants<TextBlock>(header), text => text.Text == tab.Document.DocumentTitle);
            var close = Assert.Single(Descendants<UiButton>(header));
            Assert.Same(window.CloseTabCommand, close.Command);
            Assert.Same(tab, close.CommandParameter);
        }
    }

    /// <summary>Every tab's view stays in the host; only the selected one is shown.</summary>
    private static void AssertOnlySelectedViewShown(MainWindow main, MainWindowViewModel window)
    {
        Assert.Single(window.Tabs, tab => tab.IsSelected);
        foreach (var tab in window.Tabs)
        {
            var container = Assert.IsType<ContentPresenter>(TabHost(main).ItemContainerGenerator.ContainerFromItem(tab));
            var holder = Assert.Single(Descendants<ContentControl>(container), control => ReferenceEquals(control.Content, tab.View));
            Assert.Equal(tab.IsSelected ? Visibility.Visible : Visibility.Collapsed, holder.Visibility);
        }
    }

    private static ItemsControl TabHost(MainWindow main) => Assert.IsAssignableFrom<ItemsControl>(main.FindName(TabHostName));

    private static void AssertOutlineItemsRealized(MainDocumentView view)
    {
        var outline = Assert.IsAssignableFrom<ListView>(view.FindName(OutlineListName));
        for (var index = 0; index < OutlineHeadings.Length; index++)
        {
            var container = Assert.IsAssignableFrom<ListViewItem>(outline.ItemContainerGenerator.ContainerFromIndex(index));
            var expected = string.IsNullOrWhiteSpace(OutlineHeadings[index].Text) ? UntitledHeadingText : OutlineHeadings[index].Text;
            Assert.Contains(Descendants<TextBlock>(container), text => text.Text == expected);
        }
    }

    private static MenuItem MenuEntry(ContextMenu menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(entry => entry.Header as string == header || AutomationProperties.GetName(entry) == header);

    /// <summary>The flyout gets its placement target when the button opens it; setting it here binds the menu without ever showing its popup.</summary>
    private static ContextMenu RecentMenu(FrameworkElement root)
    {
        var button = Assert.Single(Descendants<DropDownButton>(root));
        var menu = Assert.IsType<ContextMenu>(button.Flyout);
        menu.PlacementTarget = button;
        Assert.False(menu.IsOpen);
        return menu;
    }

    private static List<T> Descendants<T>(DependencyObject parent)
        where T : DependencyObject
    {
        var found = new List<T>();
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                found.Add(match);
            }

            found.AddRange(Descendants<T>(child));
        }

        return found;
    }

    [Fact]
    public Task EditView_PutsTheEditorLeftOfThePreview_WithAMinimumWidthOnBoth_AndNoBindingErrors() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();

        // The page is never attached in this window, so a fake surface lets the document load; the editor is the real one.
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await document.OpenPathAsync(WriteDocument("edit.md"));
            var editorColumn = Assert.IsType<ColumnDefinition>(view.FindName("EditorColumn"));
            var previewColumn = Assert.IsType<ColumnDefinition>(view.FindName("PreviewColumn"));
            var splitter = Assert.IsType<GridSplitter>(view.FindName("PaneSplitter"));
            var host = Assert.IsType<ContentPresenter>(view.FindName("EditorHost"));
            var preview = Assert.IsType<Grid>(view.FindName(DocumentAreaName));
            var minimum = (double)view.FindResource("PaneMinWidth");
            await LayOutAsync(TemplateRoot(main.Window));
            Assert.Equal(0, editorColumn.ActualWidth);
            Assert.Equal(Visibility.Collapsed, splitter.Visibility);
            Assert.Null(host.Content);

            await document.ToggleEditCommand.ExecuteAsync(null);
            await LayOutAsync(TemplateRoot(main.Window));

            Assert.True(document.IsEditing);
            Assert.Same(document.Editor!.View, host.Content);
            Assert.True(Grid.GetColumn(host) < Grid.GetColumn(splitter));
            Assert.True(Grid.GetColumn(splitter) < Grid.GetColumn(preview));
            Assert.Equal(Visibility.Visible, splitter.Visibility);
            Assert.True(editorColumn.ActualWidth >= minimum);
            Assert.True(previewColumn.ActualWidth >= minimum);

            // Dragging the splitter to either edge stops at the minimum.
            editorColumn.Width = new GridLength(1);
            await LayOutAsync(TemplateRoot(main.Window));
            Assert.True(editorColumn.ActualWidth >= minimum);
            editorColumn.Width = new GridLength(1, GridUnitType.Star);
            previewColumn.Width = new GridLength(1);
            await LayOutAsync(TemplateRoot(main.Window));
            Assert.True(previewColumn.ActualWidth >= minimum);

            await document.ToggleEditCommand.ExecuteAsync(null);
            await LayOutAsync(TemplateRoot(main.Window));

            Assert.False(document.IsEditing);
            Assert.Null(host.Content);
            Assert.Equal(0, editorColumn.ActualWidth);
            Assert.Equal(Visibility.Collapsed, splitter.Visibility);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task FindBox_CentresOverTheWholeBody_NotJustThePage_WhileTheOutlineAndTheEditorAreOpen() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await document.OpenPathAsync(WriteDocument("find-body.md"));
            document.ShowOutline = true;
            await document.ToggleEditCommand.ExecuteAsync(null);
            await LayOutAsync(TemplateRoot(main.Window));

            var popup = Named<MainFindPopup>(view, FindPopupName);
            var body = Named<FrameworkElement>(view, BodyAreaName);
            var outline = Named<FrameworkElement>(view, OutlineListName);
            var editor = Named<FrameworkElement>(view, "EditorHost");
            var page = Named<FrameworkElement>(view, DocumentAreaName);

            // Centre placement puts the card in the middle of its target with no sideways shift, so the target is what decides where it floats.
            Assert.Same(body, popup.PlacementTarget);
            Assert.Equal(PlacementMode.Center, popup.Placement);
            Assert.Equal(0, popup.HorizontalOffset);

            double Left(FrameworkElement element) => element.TranslatePoint(default, body).X;
            double Right(FrameworkElement element) => Left(element) + element.ActualWidth;

            Assert.True(Left(outline) < Left(editor) && Left(editor) < Left(page), "The outline, the editor and the page sit side by side.");
            Assert.True(Left(outline) >= -LayoutTolerance && Right(page) <= body.ActualWidth + LayoutTolerance, "The body holds all three panes.");
            Assert.True(body.ActualWidth > page.ActualWidth + editor.ActualWidth, "The body is wider than the page and the editor together.");
            Assert.True(Math.Abs(((Left(page) + Right(page)) / 2) - (body.ActualWidth / 2)) > LayoutTolerance, "The middle of the page is not the middle of the app.");
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task EditView_ShowsAPencilToggleAndASaveButtonOnlyWhileEditing() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await document.OpenPathAsync(WriteDocument("edit.md"));
            await LayOutAsync(TemplateRoot(main.Window));
            var edit = ButtonNamed(view, "Edit");
            var save = ButtonNamed(view, "Save");
            Assert.Same(document.ToggleEditCommand, edit.Command);
            Assert.Same(document.SaveCommand, save.Command);
            Assert.Equal(Visibility.Collapsed, save.Visibility);

            await document.ToggleEditCommand.ExecuteAsync(null);
            await LayOutAsync(TemplateRoot(main.Window));

            Assert.Equal(Visibility.Visible, save.Visibility);
            Assert.False(save.IsEnabled);
            Assert.Equal("Close the editor (Ctrl+E)", edit.ToolTip);

            await document.ToggleEditCommand.ExecuteAsync(null);
            await LayOutAsync(TemplateRoot(main.Window));

            Assert.Equal(Visibility.Collapsed, save.Visibility);
            Assert.Equal("Edit side by side (Ctrl+E)", edit.ToolTip);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task ClosingAWindowWithUnsavedChanges_AsksFirst_AndClosesOnlyOnceTheyAreDealtWith() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        var editors = new FakeMarkdownEditorFactory();
        var prompt = new FakeUnsavedChangesPrompt();
        using var provider = BuildProvider(services =>
        {
            services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface());
            services.AddSingleton<IMarkdownEditorFactory>(editors);
            services.AddSingleton<IUnsavedChangesPrompt>(prompt);
        });
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var closed = false;
        main.Window.Closed += (_, _) => closed = true;
        await document.OpenPathAsync(WriteDocument("close.md"));
        await document.ToggleEditCommand.ExecuteAsync(null);
        editors.Latest.Type("# Changed\n");

        prompt.Choice = UnsavedChangesChoice.Cancel;
        main.Window.Close();
        await WaitUntilAsync(() => prompt.SaveQuestions.Count == 1);
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        Assert.False(closed);
        Assert.True(document.IsDirty);

        prompt.Choice = UnsavedChangesChoice.Discard;
        main.Window.Close();
        await WaitUntilAsync(() => closed);

        Assert.Equal(2, prompt.SaveQuestions.Count);
        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task Toolbar_KeepsOnlyTheViewTools_AndHidesTheFileActionsInTheMenuAtTheRight() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await document.OpenPathAsync(WriteDocument("menu.md"));
            await LayOutAsync(TemplateRoot(main.Window));
            var bar = Named<FrameworkElement>(view, CommandBarName);

            var names = Descendants<UiButton>(bar).Select(button => AutomationProperties.GetName(button)).ToList();
            Assert.DoesNotContain("Back", names);
            Assert.DoesNotContain("Forward", names);
            Assert.DoesNotContain("Open file", names);
            Assert.DoesNotContain("Reload", names);
            Assert.DoesNotContain("Print", names);
            Assert.DoesNotContain("Show in folder", names);
            Assert.DoesNotContain("Settings", names);
            Assert.Contains("Outline", names);
            Assert.Contains("Find", names);
            Assert.Contains("Edit", names);
            Assert.DoesNotContain("Zoom in", names);
            Assert.DoesNotContain("Zoom out", names);
            Assert.Contains("Change theme", names);

            var menuButton = Assert.Single(Descendants<DropDownButton>(bar));
            Assert.Equal("Menu", AutomationProperties.GetName(menuButton));
            var theme = Descendants<UiButton>(bar).Single(button => AutomationProperties.GetName(button) == "Change theme");
            Assert.True(menuButton.TranslatePoint(default, bar).X > theme.TranslatePoint(default, bar).X, "The menu button belongs at the right end of the toolbar.");

            var menu = RecentMenu(view);
            Assert.Same(document.OpenFileCommand, MenuEntry(menu, "Open file...").Command);
            Assert.Same(document.ReloadCommand, MenuEntry(menu, "Reload").Command);
            Assert.Same(document.PrintCommand, MenuEntry(menu, "Print...").Command);
            Assert.Same(document.ShowInFolderCommand, MenuEntry(menu, "Show in folder").Command);
            Assert.Same(document.OpenSettingsCommand, MenuEntry(menu, "Settings").Command);
            Assert.Same(document.OpenAboutCommand, MenuEntry(menu, "About").Command);

            // About closes the menu, behind a separator of its own.
            var items = menu.Items.Cast<object>().ToList();
            var settingsAt = items.IndexOf(MenuEntry(menu, "Settings"));
            Assert.IsType<Separator>(items[settingsAt + 1]);
            Assert.Same(MenuEntry(menu, "About"), items[settingsAt + 2]);
            Assert.Equal(settingsAt + 3, items.Count);
            Assert.Equal("Ctrl+O", MenuEntry(menu, "Open file...").InputGestureText);
            Assert.Equal("F5", MenuEntry(menu, "Reload").InputGestureText);
            Assert.Equal("Ctrl+P", MenuEntry(menu, "Print...").InputGestureText);
            Assert.Equal("Ctrl+,", MenuEntry(menu, "Settings").InputGestureText);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task TheRecentFilesEntry_FollowsTheSetting_AndIsOffWhenThereAreNone() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        var settings = provider.GetRequiredService<ISettingsService>();
        settings.Update(current => current with { RecentFiles = [] });
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await LayOutAsync(TemplateRoot(main.Window));
            var recents = MenuEntry(RecentMenu(view), RecentFilesHeader);
            Assert.False(recents.IsEnabled);
            Assert.Equal(Visibility.Visible, recents.Visibility);

            settings.Update(current => current.WithRecentFile(WriteDocument("remembered.md")));
            Assert.True(recents.IsEnabled);

            settings.Update(current => current with { RecentFilesEnabled = false });
            Assert.Equal(Visibility.Collapsed, recents.Visibility);
            Assert.False(recents.IsEnabled);

            settings.Update(current => current with { RecentFilesEnabled = true });
            Assert.Equal(Visibility.Visible, recents.Visibility);
            Assert.True(recents.IsEnabled);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task Toolbar_PutsEditBeforeFind_WithSaveBesideEdit() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await document.OpenPathAsync(WriteDocument("order.md"));
            await document.ToggleEditCommand.ExecuteAsync(null);
            await LayOutAsync(TemplateRoot(main.Window));
            var bar = Named<FrameworkElement>(view, CommandBarName);

            double LeftOf(string name) => ButtonNamed(view, name).TranslatePoint(default, bar).X;

            Assert.True(LeftOf("Outline") < LeftOf("Edit"));
            Assert.True(LeftOf("Edit") < LeftOf("Save"));
            Assert.True(LeftOf("Save") < LeftOf("Find"));
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task StatusBar_ShowsTheZoomAsAClickableNumber_BeforeTheEncoding_AndItsPopupHoldsTheZoomButtons() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider(services => services.AddScoped<IMarkdownSurface>(_ => new FakeMarkdownSurface()));
        provider.GetRequiredService<ISettingsService>().Update(current => current with { ZoomPercent = 125 });
        StartLikeTheApp(provider);
        var main = UnshownMainWindow.Create(provider);
        var document = SelectedDocument(main.ViewModel);
        var view = Assert.IsType<MainDocumentView>(main.ViewModel.SelectedTab!.View);
        try
        {
            await document.OpenPathAsync(WriteDocument("zoom.md"));
            await LayOutAsync(TemplateRoot(main.Window));
            var zoom = Named<UiButton>(view, "ZoomButton");
            var bar = Named<FrameworkElement>(view, CommandBarName);

            Assert.Equal("125%", zoom.Content);
            Assert.True(zoom.ActualHeight < CompactBarHeight - 2, "The zoom number is smaller than a toolbar button.");
            Assert.DoesNotContain(Descendants<UiButton>(bar), button => AutomationProperties.GetName(button).StartsWith("Zoom", StringComparison.Ordinal));

            var details = Descendants<TextBlock>(view).Single(text => text.Text == document.StatusDetails);
            Assert.True(zoom.TranslatePoint(default, view).X < details.TranslatePoint(default, view).X, "The zoom comes before the encoding.");
            Assert.InRange(
                zoom.TranslatePoint(default, view).Y + (zoom.ActualHeight / 2) - details.TranslatePoint(default, view).Y - (details.ActualHeight / 2),
                -2,
                2);

            var popup = Named<System.Windows.Controls.Primitives.Popup>(view, "ZoomPopup");
            Assert.False(popup.IsOpen);
            Assert.False(popup.StaysOpen);
            var buttons = Descendants<UiButton>(Assert.IsAssignableFrom<DependencyObject>(popup.Child));
            Assert.Same(document.ZoomOutCommand, Assert.Single(buttons, button => AutomationProperties.GetName(button) == "Zoom out").Command);
            Assert.Same(document.ZoomInCommand, Assert.Single(buttons, button => AutomationProperties.GetName(button) == "Zoom in").Command);
            var reset = Assert.Single(buttons, button => AutomationProperties.GetName(button) == "Reset zoom");
            Assert.Same(document.ZoomResetCommand, reset.Command);
            Assert.Equal("125%", reset.Content);

            document.ZoomInCommand.Execute(null);
            Assert.Equal(document.ZoomText, zoom.Content);
            Assert.Equal(document.ZoomText, reset.Content);
        }
        finally
        {
            main.Window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task AboutWindow_ShowsTheIdentityTheLicenseAndEveryNotice_AndEachExpandsToItsFullText() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        StartLikeTheApp(provider);
        using var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<AboutWindow>();
        var model = Assert.IsType<AboutViewModel>(window.DataContext);
        try
        {
            var root = TemplateRoot(window);
            await LayOutAsync(root);

            var texts = Descendants<TextBlock>(root).Select(text => text.Text).ToList();
            Assert.Contains(model.ProductName, texts);
            Assert.Contains(model.Description, texts);
            Assert.Contains($"Version {model.Version}", texts);
            Assert.Contains(model.Application.Summary, texts);
            Assert.All(model.ThirdParty, notice => Assert.Contains(notice.Name, texts));

            // The license of the app comes first and every notice starts closed, so the page opens as a short list.
            var expanders = Descendants<CardExpander>(root);
            Assert.Equal(1 + model.ThirdParty.Count, expanders.Count);
            Assert.All(expanders, expander => Assert.False(expander.IsExpanded));
            var viewer = Descendants<ScrollViewer>(root).First(candidate => candidate.Content is StackPanel);
            var page = Assert.IsType<StackPanel>(viewer.Content);
            Assert.True(page.ActualWidth <= (double)window.FindResource("AboutContentMaxWidth") + LayoutTolerance);

            var notices = new[] { model.Application }.Concat(model.ThirdParty).ToList();
            foreach (var expander in expanders)
            {
                expander.IsExpanded = true;
            }

            await LayOutAtAsync(root, window.MinWidth, window.MinHeight);
            for (var index = 0; index < notices.Count; index++)
            {
                AssertNoticeLaidOut(notices[index], expanders[index], viewer);
            }
        }
        finally
        {
            window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    [Fact]
    public Task SettingsWindow_NoLongerHasAnAboutSection() => wpf.RunAsync(async () =>
    {
        using var trace = XamlSmokeTraceCollector.Start();
        using var provider = BuildProvider();
        StartLikeTheApp(provider);
        using var scope = provider.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<SettingsWindow>();
        try
        {
            var root = TemplateRoot(window);
            await LayOutAsync(root);

            var texts = Descendants<TextBlock>(root).Select(text => text.Text).ToList();
            Assert.Contains("Appearance", texts);
            Assert.DoesNotContain("About", texts);
            Assert.DoesNotContain("Third-party software", texts);
        }
        finally
        {
            window.Close();
        }

        Assert.Empty(trace.Messages);
    });

    /// <summary>An opened notice shows its whole text inside the window, wrapped, with its badge at the right of the header and its link only when it has one.</summary>
    private static void AssertNoticeLaidOut(AboutNotice notice, CardExpander expander, ScrollViewer viewer)
    {
        var body = Assert.Single(Descendants<TextBlock>(expander), text => text.Text == notice.Text);
        Assert.True(body.ActualHeight > body.LineHeight * 2, $"{notice.Name}: the license text does not wrap.");
        Assert.True(body.TranslatePoint(new Point(body.ActualWidth, 0), viewer).X <= viewer.ViewportWidth + LayoutTolerance, $"{notice.Name}: the license text runs past the window.");

        var badge = Assert.Single(Descendants<TextBlock>(expander), text => text.Text == notice.License);
        Assert.True(badge.TranslatePoint(default, expander).X > expander.ActualWidth / 2, $"{notice.Name}: the license badge is not at the right of the header.");

        var link = Assert.Single(Descendants<HyperlinkButton>(expander));
        Assert.Equal(notice.HasLink ? Visibility.Visible : Visibility.Collapsed, link.Visibility);

        if (notice.HasNote)
        {
            var note = Assert.Single(Descendants<TextBlock>(expander), text => text.Text == notice.Note);
            Assert.Equal(Visibility.Visible, note.Visibility);
        }
    }

    private static UiButton ButtonNamed(MainDocumentView view, string automationName) =>
        Descendants<UiButton>(view).First(button => AutomationProperties.GetName(button) == automationName);

    private ServiceProvider BuildProvider() => BuildProvider(_ => { });

    private ServiceProvider BuildProvider(Action<IServiceCollection> overrides)
    {
        var services = AppComposition.CreateServices();
        var locations = new FileAssociationLocations($@"{sandboxRoot}\Classes", $@"{sandboxRoot}\Capabilities", $@"{sandboxRoot}\RegisteredApplications");

        // Later registrations win: settings, registry and the WebView2 profile move into throw-away locations.
        services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(Path.Combine(folder, SettingsFileName)));
        services.AddSingleton<IFileAssociationService>(_ => new FileAssociationService(locations, ExecutablePath, IconPath, () => { }));
        services.AddSingleton(_ => new MarkdownSurfaceEnvironment(Path.Combine(folder, WebViewFolderName)));
        overrides(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>Mirrors App startup except the file association sync, which would write to the registry, and the shown windows.</summary>
    private static void StartLikeTheApp(IServiceProvider provider)
    {
        provider.GetRequiredService<ISettingsService>();
        provider.GetRequiredService<IThemeService>().Start();
    }

    private string WriteDocument(string name) => WriteDocument(name, DocumentMarkdown);

    private string WriteDocument(string name, string markdown)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, markdown);
        return path;
    }

    private static async Task AssertCleanLayoutAsync(XamlSmokeTraceCollector trace, ThemeMode mode, params Window[] windows)
    {
        var expected = mode == ThemeMode.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        Assert.Equal(expected, ApplicationThemeManager.GetAppTheme());
        foreach (var window in windows)
        {
            var root = TemplateRoot(window);
            await LayOutAsync(root);
            Assert.True(root.ActualWidth > 0 && root.ActualHeight > 0, $"{window.GetType().Name} has no size after layout.");
        }

        Assert.Empty(trace.Messages);
    }

    /// <summary>An unshown window stays Collapsed and refuses layout, so its template root is laid out instead.</summary>
    private static FrameworkElement TemplateRoot(Window window)
    {
        Assert.True(window.ApplyTemplate() || VisualTreeHelper.GetChildrenCount(window) > 0, $"{window.GetType().Name} has no template.");
        return Assert.IsAssignableFrom<FrameworkElement>(VisualTreeHelper.GetChild(window, 0));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the view model.");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>Lays the element out at the size of its content, as a popup does with its child.</summary>
    private static async Task LayOutAtContentSizeAsync(UIElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
    }

    private static Task LayOutAsync(UIElement element) => LayOutAtAsync(element, LayoutWidth, LayoutHeight);

    private static async Task LayOutAtAsync(UIElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();

        // Bindings and template work deferred by layout run before the trace is read.
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
    }
}

/// <summary>A main window built through its own scope the way the window factory builds one, but never shown.</summary>
internal sealed record UnshownMainWindow(MainWindow Window, MainWindowViewModel ViewModel)
{
    /// <summary>Closing the window disposes its scope, as the window factory does, so every tab scope goes with it.</summary>
    public static UnshownMainWindow Create(IServiceProvider provider)
    {
        var scope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainWindow>();
        var viewModel = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        window.Closed += (_, _) => scope.Dispose();
        return new UnshownMainWindow(window, viewModel);
    }
}

/// <summary>Replaces the real window factory so the manager can be driven end to end without showing a window.</summary>
internal sealed class UnshownMainWindowFactory(IServiceProvider provider) : IMainWindowFactory
{
    public MainWindowViewModel Create(MainWindowViewModel? cascadeFrom) => UnshownMainWindow.Create(provider).ViewModel;
}

/// <summary>Collects WPF data binding, resource and markup diagnostics at warning level or worse.</summary>
internal sealed class XamlSmokeTraceCollector : TraceListener
{
    private readonly Lock gate = new();
    private readonly List<string> messages = [];
    private readonly StringBuilder pending = new();

    private XamlSmokeTraceCollector()
    {
    }

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (gate)
            {
                return messages.ToArray();
            }
        }
    }

    private static IEnumerable<TraceSource> Sources =>
    [
        PresentationTraceSources.DataBindingSource,
        PresentationTraceSources.ResourceDictionarySource,
        PresentationTraceSources.MarkupSource,
    ];

    public static XamlSmokeTraceCollector Start()
    {
        var collector = new XamlSmokeTraceCollector();

        // Refresh turns WPF tracing on without a debugger and resets levels, so levels are set after it.
        PresentationTraceSources.Refresh();
        foreach (var source in Sources)
        {
            source.Listeners.Add(collector);
            source.Switch.Level = SourceLevels.Warning;
        }

        return collector;
    }

    public override void Write(string? message)
    {
        lock (gate)
        {
            pending.Append(message);
        }
    }

    public override void WriteLine(string? message)
    {
        lock (gate)
        {
            pending.Append(message);
            messages.Add(pending.ToString());
            pending.Clear();
        }
    }

    protected override void Dispose(bool disposing)
    {
        foreach (var source in Sources)
        {
            source.Listeners.Remove(this);
            source.Switch.Level = SourceLevels.Off;
        }

        base.Dispose(disposing);
    }
}
