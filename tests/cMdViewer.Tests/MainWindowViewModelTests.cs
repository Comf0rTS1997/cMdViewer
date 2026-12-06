using System.ComponentModel;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class MainWindowViewModelTests
{
    private const string GuideMarkdown = "# Guide\n\nBody.\n";
    private const string OtherMarkdown = "# Other\n\nMore.\n";

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    [Fact]
    public void Construction_StartsWithOneEmptySelectedTabAndTheSavedWindowState()
    {
        using var harness = new MainWindowHarness(new AppSettings { WindowWidth = 900, WindowHeight = 700, IsMaximized = true });

        var window = harness.CreateWindow();

        var tab = Assert.Single(window.Tabs);
        Assert.Same(tab, window.SelectedTab);
        Assert.True(tab.IsSelected);
        Assert.True(window.HasEmptySelectedTab);
        Assert.Equal("New tab", tab.Document.DocumentTitle);
        Assert.Equal(900, window.WindowWidth);
        Assert.Equal(700, window.WindowHeight);
        Assert.True(window.IsWindowMaximized);
    }

    [Fact]
    public void RememberWindowState_PersistsSizeAndMaximizedState()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();

        window.RememberWindowState(1280, 800, true);

        var current = harness.Settings.Current;
        Assert.Equal(1280, current.WindowWidth);
        Assert.Equal(800, current.WindowHeight);
        Assert.True(current.IsMaximized);
        Assert.Equal(1280, window.WindowWidth);
        Assert.Equal(800, window.WindowHeight);
        Assert.True(window.IsWindowMaximized);
    }

    [Fact]
    public void AddTab_AppendsAndSelectsTheNewTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);

        var second = window.AddTab();

        Assert.Equal(new[] { first, second }, window.Tabs);
        Assert.Same(second, window.SelectedTab);
        Assert.False(first.IsSelected);
        Assert.True(second.IsSelected);
    }

    [Fact]
    public void SelectedTab_MovesTheSelectedFlagAndIgnoresATransientNull()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);
        var second = window.AddTab();

        window.SelectedTab = first;

        Assert.True(first.IsSelected);
        Assert.False(second.IsSelected);

        window.SelectedTab = null;

        Assert.Same(first, window.SelectedTab);
        Assert.True(first.IsSelected);
        Assert.False(second.IsSelected);
    }

    [Fact]
    public async Task OpenAsync_ReusesAnEmptySelectedTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var window = harness.CreateWindow();
        var tab = Assert.Single(window.Tabs);

        await window.OpenAsync(path);

        Assert.Same(tab, Assert.Single(window.Tabs));
        Assert.Equal(path, tab.Document.DocumentPath);
        Assert.False(window.HasEmptySelectedTab);
    }

    [Fact]
    public async Task OpenAsync_WhenTheSelectedTabShowsADocument_AddsAndSelectsANewTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var window = harness.CreateWindow();

        await window.OpenAsync(first);
        await window.OpenAsync(second);

        Assert.Equal(new[] { first, second }, PathsOf(window));
        Assert.Same(window.Tabs[1], window.SelectedTab);
    }

    [Fact]
    public async Task OpenAsync_WhileTheSelectedTabIsLoading_AddsANewTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var window = harness.CreateWindow();
        var pendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Tabs.Reader.PendingRead = pendingRead;

        var firstLoad = window.OpenAsync(first);
        Assert.False(window.HasEmptySelectedTab);
        await window.OpenAsync(second);
        pendingRead.SetResult(new DocumentSource(first, GuideMarkdown, FakeDocumentReader.EncodingName, GuideMarkdown.Length));
        await firstLoad;

        Assert.Equal(new[] { first, second }, PathsOf(window));
    }

    [Fact]
    public async Task TrySelect_SelectsTheTabThatShowsOrLoadsThePath()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var window = harness.CreateWindow();
        await window.OpenAsync(first);
        var pendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Tabs.Reader.PendingRead = pendingRead;
        var loading = window.OpenAsync(second);

        Assert.True(window.TrySelect(first.ToUpperInvariant()));
        Assert.Same(window.Tabs[0], window.SelectedTab);
        Assert.True(window.TrySelect(second));
        Assert.Same(window.Tabs[1], window.SelectedTab);
        Assert.False(window.TrySelect(Path.Combine(harness.Folder, "missing.md")));
        Assert.Same(window.Tabs[1], window.SelectedTab);

        pendingRead.SetResult(new DocumentSource(second, OtherMarkdown, FakeDocumentReader.EncodingName, OtherMarkdown.Length));
        await loading;
    }

    [Fact]
    public void CloseTab_SelectsTheRightNeighbourOrTheLeftOneAtTheEnd()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);
        var second = window.AddTab();
        var third = window.AddTab();
        window.SelectedTab = second;

        window.CloseTabCommand.Execute(null);

        Assert.Equal(new[] { first, third }, window.Tabs);
        Assert.Same(third, window.SelectedTab);
        Assert.True(third.IsSelected);

        window.CloseTabCommand.Execute(null);

        Assert.Same(first, Assert.Single(window.Tabs));
        Assert.Same(first, window.SelectedTab);
        Assert.True(first.IsSelected);
        Assert.Equal(new[] { second.Document, third.Document }, harness.Tabs.Disposed);
    }

    [Fact]
    public void CloseTab_OfAnUnselectedTab_KeepsTheSelectionAndStopsForwardingThatTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);
        var second = window.AddTab();
        var log = new OpenRequestLog();
        window.OpenRequested += log.Record;

        window.CloseTabCommand.Execute(first);
        harness.Tabs.SurfaceOf(first).RaiseFilesDropped([path]);

        Assert.Same(second, Assert.Single(window.Tabs));
        Assert.Same(second, window.SelectedTab);
        Assert.Equal(new[] { first.Document }, harness.Tabs.Disposed);
        Assert.Empty(log.Requests);
    }

    [Fact]
    public void CloseTab_OnTheLastTab_AsksToCloseTheWindowAndKeepsTheTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var tab = Assert.Single(window.Tabs);
        var closeRequests = 0;
        window.CloseRequested += (_, _) => closeRequests++;

        window.CloseTabCommand.Execute(null);

        Assert.Equal(1, closeRequests);
        Assert.Same(tab, Assert.Single(window.Tabs));
        Assert.Same(tab, window.SelectedTab);
        Assert.Empty(harness.Tabs.Disposed);
    }

    [Fact]
    public void NextAndPreviousTab_WrapAround()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);
        var second = window.AddTab();
        var third = window.AddTab();

        window.NextTabCommand.Execute(null);
        Assert.Same(first, window.SelectedTab);

        window.NextTabCommand.Execute(null);
        Assert.Same(second, window.SelectedTab);

        window.PreviousTabCommand.Execute(null);
        Assert.Same(first, window.SelectedTab);

        window.PreviousTabCommand.Execute(null);
        Assert.Same(third, window.SelectedTab);
        Assert.True(third.IsSelected);
        Assert.False(first.IsSelected);
    }

    [Fact]
    public async Task TabShortcutsFromThePage_DriveTheWindowOnceTheCallbackHasReturned()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);
        var second = window.AddTab();
        var third = window.AddTab();

        harness.Tabs.SurfaceOf(third).RaiseShortcut("nextTab");
        Assert.Same(third, window.SelectedTab);
        harness.Ui.Drain();
        await WaitUntilAsync(() => ReferenceEquals(first, window.SelectedTab));

        harness.Tabs.SurfaceOf(first).RaiseShortcut("previousTab");
        harness.Ui.Drain();
        await WaitUntilAsync(() => ReferenceEquals(third, window.SelectedTab));

        harness.Tabs.SurfaceOf(third).RaiseShortcut("closeTab");
        Assert.Equal(3, window.Tabs.Count);
        harness.Ui.Drain();

        // The tab is disposed right after it leaves the list, on the thread the continuation runs on, so the list alone does not say it is done.
        await WaitUntilAsync(() => window.Tabs.Count == 2 && harness.Tabs.Disposed.Count == 1);

        Assert.Equal(new[] { first, second }, window.Tabs);
        Assert.Same(second, window.SelectedTab);
        Assert.Equal(new[] { third.Document }, harness.Tabs.Disposed);

        harness.Tabs.SurfaceOf(second).RaiseShortcut("not-a-shortcut");

        Assert.Equal(0, harness.Ui.PendingYields);
        Assert.Same(second, window.SelectedTab);
    }

    [Fact]
    public void ShowTabs_InWindowMode_FollowsTheTabCount()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var changed = RecordPropertyChanges(window);
        Assert.False(window.ShowTabs);

        var second = window.AddTab();

        Assert.True(window.ShowTabs);
        Assert.Contains(nameof(MainWindowViewModel.ShowTabs), changed);

        window.CloseTabCommand.Execute(second);

        Assert.False(window.ShowTabs);
    }

    [Fact]
    public void ShowTabs_InTabMode_IsOnForOneTabAndFollowsALiveModeChange()
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = OpenMode.NewTab });
        var window = harness.CreateWindow();
        Assert.True(window.ShowTabs);
        var changed = RecordPropertyChanges(window);

        harness.Settings.Update(current => current with { OpenMode = OpenMode.NewWindow });

        Assert.False(window.ShowTabs);
        Assert.Equal(new[] { nameof(MainWindowViewModel.ShowTabs) }, changed);

        harness.Settings.Update(current => current with { ZoomPercent = 150 });

        Assert.Single(changed);
    }

    [Fact]
    public void TabOpenRequests_AreRaisedAgainWithTheWindowAsSender()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var window = harness.CreateWindow();
        var log = new OpenRequestLog();
        window.OpenRequested += log.Record;

        harness.Tabs.SurfaceOf(Assert.Single(window.Tabs)).RaiseFilesDropped([path]);

        log.AssertSingle(window, [path]);
        Assert.Single(window.Tabs);
    }

    [Fact]
    public void Dispose_DisposesEveryTabStopsListeningAndRaisesClosedOnce()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var first = Assert.Single(window.Tabs);
        var second = window.AddTab();
        var closed = 0;
        window.Closed += (_, _) => closed++;

        window.Dispose();
        var changed = RecordPropertyChanges(window);
        harness.Settings.Update(current => current with { OpenMode = OpenMode.NewTab });
        window.Dispose();

        Assert.Equal(new[] { first.Document, second.Document }, harness.Tabs.Disposed);
        Assert.Equal(1, closed);
        Assert.Empty(changed);
        Assert.Throws<ObjectDisposedException>(() => window.AddTab());
    }

    private static string?[] PathsOf(MainWindowViewModel window) => window.Tabs.Select(tab => tab.Document.DocumentPath).ToArray();

    private static List<string?> RecordPropertyChanges(INotifyPropertyChanged source)
    {
        var names = new List<string?>();
        source.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the window view model.");
            await Task.Delay(PollInterval);
        }
    }
}
