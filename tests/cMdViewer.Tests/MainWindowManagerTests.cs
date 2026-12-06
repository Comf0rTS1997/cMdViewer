using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class MainWindowManagerTests
{
    private const string GuideMarkdown = "# Guide\n\nBody.\n";

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    [Theory]
    [InlineData(OpenMode.NewWindow)]
    [InlineData(OpenMode.NewTab)]
    public async Task StartAsync_WithoutPaths_ShowsOneEmptyWindow(OpenMode mode)
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = mode });
        var manager = harness.CreateManager();

        await manager.StartAsync([]);

        var window = Assert.Single(manager.Windows);
        Assert.Same(window, Assert.Single(harness.WindowFactory.Created));
        Assert.Null(Assert.Single(harness.WindowFactory.CascadeOrigins));
        Assert.Single(window.Tabs);
        Assert.True(window.HasEmptySelectedTab);
    }

    [Fact]
    public async Task StartAsync_CalledTwice_Throws()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var manager = harness.CreateManager();
        await manager.StartAsync([]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync([]));
    }

    [Fact]
    public async Task WindowMode_StartWithSeveralPaths_OpensOneWindowEachCascadingFromThePreviousOne()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();

        await manager.StartAsync([first, second]);

        Assert.Equal(2, manager.Windows.Count);
        Assert.Equal(new[] { first }, PathsOf(manager.Windows[0]));
        Assert.Equal(new[] { second }, PathsOf(manager.Windows[1]));
        Assert.Equal(new[] { null, manager.Windows[0] }, harness.WindowFactory.CascadeOrigins);
    }

    [Fact]
    public async Task TabMode_StartWithSeveralPaths_OpensThemAsTabsOfOneWindow()
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = OpenMode.NewTab });
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();

        await manager.StartAsync([first, second]);

        var window = Assert.Single(manager.Windows);
        Assert.Equal(new[] { first, second }, PathsOf(window));
        Assert.Same(window.Tabs[1], window.SelectedTab);
    }

    [Theory]
    [InlineData(OpenMode.NewWindow)]
    [InlineData(OpenMode.NewTab)]
    public async Task OpeningAFileAlreadyShown_SelectsItsTabAndActivatesItsWindowWithoutLoadingAgain(OpenMode mode)
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = mode });
        var shown = harness.WriteFile("shown.md", GuideMarkdown);
        var other = harness.WriteFile("other.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([shown]);
        var showing = manager.Windows[0];
        await manager.OpenAsync([other], showing);
        var windowCount = manager.Windows.Count;
        var tabCount = harness.Tabs.Created.Count;

        await manager.OpenAsync([shown.ToUpperInvariant()], null);

        Assert.Equal(windowCount, manager.Windows.Count);
        Assert.Equal(tabCount, harness.Tabs.Created.Count);
        Assert.Same(showing.Tabs[0], showing.SelectedTab);
        Assert.Same(showing, harness.WindowFactory.Activations[^1]);
        Assert.Single(harness.Tabs.SurfaceOf(showing.Tabs[0]).Shows);
    }

    [Fact]
    public async Task DroppingAFileShownInAnotherWindow_BringsThatWindowForward()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second]);
        var showing = manager.Windows[0];
        var dropTarget = manager.Windows[1];

        harness.Tabs.SurfaceOf(Assert.Single(dropTarget.Tabs)).RaiseFilesDropped([first]);

        Assert.Equal(2, manager.Windows.Count);
        Assert.Same(showing, harness.WindowFactory.Activations[^1]);
        Assert.Single(dropTarget.Tabs);
        Assert.Single(harness.Tabs.SurfaceOf(showing.Tabs[0]).Shows);
    }

    [Fact]
    public async Task TabMode_ReusesTheEmptySelectedTab()
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = OpenMode.NewTab });
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([]);

        await manager.OpenAsync([path], null);

        var window = Assert.Single(manager.Windows);
        Assert.Equal(new[] { path }, PathsOf(window));
    }

    [Fact]
    public async Task TabMode_OpensInANewTabOfTheOriginRatherThanTheActiveWindow()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var third = harness.WriteFile("third.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second]);
        harness.Settings.Update(current => current with { OpenMode = OpenMode.NewTab });
        var origin = manager.Windows[0];
        var active = manager.Windows[1];

        await manager.OpenAsync([third], origin);

        Assert.Equal(new[] { first, third }, PathsOf(origin));
        Assert.Same(origin.Tabs[1], origin.SelectedTab);
        Assert.Equal(new[] { second }, PathsOf(active));
        Assert.Same(origin, harness.WindowFactory.Activations[^1]);
    }

    [Fact]
    public async Task TabMode_WithoutOrigin_OpensInTheWindowTheUserActivatedLast()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var third = harness.WriteFile("third.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second]);
        harness.Settings.Update(current => current with { OpenMode = OpenMode.NewTab });
        var activated = manager.Windows[0];

        activated.NotifyActivated();
        await manager.OpenAsync([third], null);

        Assert.Equal(new[] { first, third }, PathsOf(activated));
        Assert.Equal(new[] { second }, PathsOf(manager.Windows[1]));
    }

    [Fact]
    public async Task WindowMode_ReusesTheOriginWhileItsSelectedTabIsEmptyElseOpensACascadedWindow()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([]);
        var origin = manager.Windows[0];

        await manager.OpenAsync([first], origin);

        Assert.Same(origin, Assert.Single(manager.Windows));
        Assert.Equal(new[] { first }, PathsOf(origin));

        await manager.OpenAsync([second], origin);

        Assert.Equal(2, manager.Windows.Count);
        Assert.Equal(new[] { first }, PathsOf(origin));
        Assert.Equal(new[] { second }, PathsOf(manager.Windows[1]));
        Assert.Same(origin, harness.WindowFactory.CascadeOrigins[^1]);
        Assert.Same(manager.Windows[1], harness.WindowFactory.Activations[^1]);
    }

    [Fact]
    public async Task WindowMode_WithoutOrigin_ReusesTheActiveWindowWhileItsSelectedTabIsEmpty()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first]);
        var window = manager.Windows[0];
        window.AddTab();

        await manager.OpenAsync([second], null);

        Assert.Same(window, Assert.Single(manager.Windows));
        Assert.Equal(new[] { first, second }, PathsOf(window));
    }

    [Theory]
    [InlineData(OpenMode.NewWindow)]
    [InlineData(OpenMode.NewTab)]
    public async Task SeveralPathsInOneCall_OpenInOrderAndADuplicateInsideTheBatchLoadsOnce(OpenMode mode)
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = mode });
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([]);
        var origin = manager.Windows[0];

        await manager.OpenAsync([first, second, first], origin);

        var opened = manager.Windows.SelectMany(PathsOf).ToArray();
        Assert.Equal(new[] { first, second }, opened);
        Assert.Equal(mode == OpenMode.NewTab ? 1 : 2, manager.Windows.Count);
        Assert.Equal(2, harness.Tabs.Created.Count);
        Assert.Single(harness.Tabs.SurfaceOf(origin.Tabs[0]).Shows);
        Assert.Same(origin.Tabs[0], origin.SelectedTab);
    }

    [Fact]
    public async Task SeveralPathsInOneCall_LoadConcurrentlyAndTheTaskWaitsForAll()
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = OpenMode.NewTab });
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([]);
        var window = manager.Windows[0];
        var pendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Tabs.Reader.PendingRead = pendingRead;

        var opening = manager.OpenAsync([first, second], null);
        await WaitUntilAsync(() => window.Tabs[1].Document is { DocumentPath: not null, IsLoading: false });

        Assert.False(opening.IsCompleted);
        Assert.True(window.Tabs[0].Document.IsLoading);

        pendingRead.SetResult(new DocumentSource(first, GuideMarkdown, FakeDocumentReader.EncodingName, GuideMarkdown.Length));
        await opening;

        Assert.Equal(new[] { first, second }, PathsOf(window));
    }

    [Fact]
    public async Task WindowMode_SecondLaunchWithoutFiles_OpensAnEmptyWindowWhenTheActiveOneShowsADocument()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([path]);
        var first = manager.Windows[0];

        await manager.OpenAsync([], null);

        Assert.Equal(2, manager.Windows.Count);
        var created = manager.Windows[1];
        Assert.True(created.HasEmptySelectedTab);
        Assert.Same(first, harness.WindowFactory.CascadeOrigins[^1]);
        Assert.Same(created, harness.WindowFactory.Activations[^1]);
    }

    [Fact]
    public async Task WindowMode_SecondLaunchWithoutFiles_OnlyBringsAnEmptyActiveWindowForward()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var manager = harness.CreateManager();
        await manager.StartAsync([]);
        var window = manager.Windows[0];
        var activations = harness.WindowFactory.Activations.Count;

        await manager.OpenAsync([], null);

        Assert.Same(window, Assert.Single(manager.Windows));
        Assert.Equal(activations + 1, harness.WindowFactory.Activations.Count);
        Assert.Same(window, harness.WindowFactory.Activations[^1]);
    }

    [Fact]
    public async Task TabMode_SecondLaunchWithoutFiles_BringsTheActiveWindowForward()
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = OpenMode.NewTab });
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([path]);
        var window = manager.Windows[0];

        await manager.OpenAsync([], null);

        Assert.Same(window, Assert.Single(manager.Windows));
        Assert.Single(window.Tabs);
        Assert.Same(window, harness.WindowFactory.Activations[^1]);
    }

    [Fact]
    public async Task NewWindow_CascadesFromTheActiveWindowAndBecomesActive()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var third = harness.WriteFile("third.md", GuideMarkdown);
        var fourth = harness.WriteFile("fourth.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second]);

        manager.Windows[0].NotifyActivated();
        await manager.OpenAsync([third], null);
        await manager.OpenAsync([fourth], null);

        Assert.Equal(4, manager.Windows.Count);
        Assert.Equal(new[] { null, manager.Windows[0], manager.Windows[0], manager.Windows[2] }, harness.WindowFactory.CascadeOrigins);
        Assert.Equal(new[] { fourth }, PathsOf(manager.Windows[3]));
    }

    [Fact]
    public async Task ClosedWindow_IsForgottenAndTheActiveWindowFallsBackToTheLastRemaining()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var third = harness.WriteFile("third.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second, third]);
        var (left, middle, right) = (manager.Windows[0], manager.Windows[1], manager.Windows[2]);

        left.Dispose();
        right.Dispose();

        Assert.Same(middle, Assert.Single(manager.Windows));

        await manager.OpenAsync([third], null);

        Assert.Equal(2, manager.Windows.Count);
        Assert.Same(middle, harness.WindowFactory.CascadeOrigins[^1]);
        Assert.Equal(new[] { third }, PathsOf(manager.Windows[1]));
    }

    [Fact]
    public async Task AfterTheLastWindowClosed_AnOpenCreatesAFreshWindow()
    {
        using var harness = new MainWindowHarness(new AppSettings { OpenMode = OpenMode.NewTab });
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first]);

        manager.Windows[0].Dispose();
        Assert.Empty(manager.Windows);
        await manager.OpenAsync([second], null);

        var window = Assert.Single(manager.Windows);
        Assert.Equal(new[] { second }, PathsOf(window));
        Assert.Null(harness.WindowFactory.CascadeOrigins[^1]);
    }

    [Fact]
    public async Task OriginThatAlreadyClosed_CountsAsNoOrigin()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var third = harness.WriteFile("third.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second]);
        harness.Settings.Update(current => current with { OpenMode = OpenMode.NewTab });
        var closed = manager.Windows[0];
        var remaining = manager.Windows[1];

        closed.Dispose();
        await manager.OpenAsync([third], closed);

        Assert.Same(remaining, Assert.Single(manager.Windows));
        Assert.Equal(new[] { second, third }, PathsOf(remaining));
        Assert.Single(closed.Tabs);
    }

    [Theory]
    [InlineData(OpenMode.NewWindow)]
    [InlineData(OpenMode.NewTab)]
    public async Task WindowOpenRequests_AreRoutedWithThatWindowAsOrigin(OpenMode mode)
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", GuideMarkdown);
        var dropped = harness.WriteFile("dropped.md", GuideMarkdown);
        var manager = harness.CreateManager();
        await manager.StartAsync([first, second]);
        harness.Settings.Update(current => current with { OpenMode = mode });
        var origin = manager.Windows[0];
        var active = manager.Windows[1];

        harness.Tabs.SurfaceOf(origin.Tabs[0]).RaiseFilesDropped([dropped]);
        var target = mode == OpenMode.NewTab ? origin : manager.Windows[^1];
        await WaitUntilAsync(() => target.Tabs[^1].Document is { DocumentPath: not null, IsLoading: false });

        Assert.Equal(dropped, target.Tabs[^1].Document.DocumentPath);
        Assert.Equal(mode == OpenMode.NewTab ? 2 : 3, manager.Windows.Count);
        Assert.Same(target, harness.WindowFactory.Activations[^1]);
        if (mode == OpenMode.NewWindow)
        {
            Assert.Same(active, harness.WindowFactory.CascadeOrigins[^1]);
        }
    }

    private static string?[] PathsOf(MainWindowViewModel window) => window.Tabs.Select(tab => tab.Document.DocumentPath).ToArray();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the windows.");
            await Task.Delay(PollInterval);
        }
    }
}
