using System.ComponentModel;
using System.Windows.Media;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace cMdViewer.Tests;

public sealed class MainViewModelTests
{
    private const string GuideMarkdown = "# Intro\n\nSome text.\n\n## Details\n\nMore text.\n";
    private const string OtherMarkdown = "# Other\n\n## Target Here\n\nBody.\n";
    private const int ZoomPrecision = 6;
    private const int LongScriptErrorLength = 1000;
    private const int MaxShownErrorLength = 400;
    private const string RenderProcessExited = "RenderProcessExited";
    private const string BrowserProcessExited = "BrowserProcessExited";

    // Each topic renders to more HTML than one section holds, so every heading starts a section and there are more of them than the stream buffers.
    private const int ManySectionTopics = 40;
    private const int ParagraphsPerTopic = 44;
    private const string FillerParagraph = "Words that fill the topic out to a whole section of the document. ";
    private const int FillerRepeats = 6;

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    [Fact]
    public void Construction_TakesInitialStateFromSettings()
    {
        var recent = Path.Combine(Path.GetTempPath(), "a.md");
        using var harness = new MainViewModelHarness(new AppSettings
        {
            ShowOutline = false,
            ZoomPercent = 125,
            Theme = ThemeMode.Dark,
            RecentFiles = [recent],
        });

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowOutline);
        Assert.Equal("cMdViewer", viewModel.WindowTitle);
        Assert.False(viewModel.HasDocument);
        Assert.Equal(125, viewModel.ZoomPercent);
        Assert.Equal("125%", viewModel.ZoomText);
        Assert.Equal(1.25, harness.Surface.ZoomFactor, ZoomPrecision);
        Assert.Equal(SymbolRegular.WeatherMoon24, viewModel.ThemeSymbol);
        Assert.Equal("Theme: Dark — click to change", viewModel.ThemeToolTip);
        Assert.True(viewModel.HasRecentFiles);
        Assert.Equal("a.md", Assert.Single(viewModel.RecentFiles).Name);
    }

    [Fact]
    public void Initialize_CalledTwice_Throws()
    {
        using var harness = new MainViewModelHarness();

        Assert.Throws<InvalidOperationException>(harness.ViewModel.Initialize);
    }

    [Fact]
    public async Task OpenPath_PopulatesTitleStatusOutlineHistoryAndRecents()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        var changed = RecordPropertyChanges(viewModel);

        await viewModel.OpenPathAsync(path);

        Assert.Equal(path, viewModel.DocumentPath);
        Assert.True(viewModel.HasDocument);
        Assert.Equal("guide.md - cMdViewer", viewModel.WindowTitle);
        Assert.Equal($"UTF-8 · {FileSizeFormatter.Format(new FileInfo(path).Length)} · 8 lines", viewModel.StatusDetails);
        Assert.Equal(new[] { "intro", "details" }, viewModel.Outline.Select(item => item.Id));
        Assert.False(viewModel.IsLoading);
        Assert.Equal(1.0, viewModel.LoadProgress);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(path, harness.History.Current);
        Assert.Equal(new[] { path }, harness.Settings.Current.RecentFiles);
        Assert.Equal(path, Assert.Single(viewModel.RecentFiles).Path);
        Assert.True(viewModel.HasRecentFiles);
        Assert.Contains(nameof(MainViewModel.WindowTitle), changed);
        Assert.Contains(nameof(MainViewModel.HasDocument), changed);
        Assert.Contains(nameof(MainViewModel.HasRecentFiles), changed);
    }

    [Fact]
    public async Task OpenPath_StreamsSectionsToSurfaceAndFocusesIt()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);

        await harness.ViewModel.OpenPathAsync(path);

        var show = Assert.Single(harness.Surface.Shows);
        Assert.Equal(path, show.Path);
        Assert.False(show.KeepPosition);
        Assert.NotEmpty(show.Sections);
        Assert.Contains("Some text.", show.Html);
        Assert.Contains("More text.", show.Html);
        Assert.Equal(1, harness.Surface.FocusCount);
    }

    [Fact]
    public async Task OpenPath_WhileAnotherLoadIsRunning_CancelsTheFirst()
    {
        using var harness = new MainViewModelHarness();
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var viewModel = harness.ViewModel;
        harness.Surface.HoldNextShow = new TaskCompletionSource();

        var firstLoad = viewModel.OpenPathAsync(first);
        Assert.True(viewModel.IsLoading);
        await viewModel.OpenPathAsync(second);
        await firstLoad;

        Assert.True(harness.Surface.Shows[0].Token.IsCancellationRequested);
        Assert.Empty(harness.Surface.Shows[0].Sections);
        Assert.Equal(second, viewModel.DocumentPath);
        Assert.Equal(new[] { "other", "target-here" }, viewModel.Outline.Select(item => item.Id));
        Assert.False(viewModel.IsLoading);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task OpenPath_RendersBeforeTheSurfaceReads_AndShowsEverySectionOnceItDoes()
    {
        var renderer = new ObservedDocumentRenderer();
        using var harness = new MainViewModelHarness(new AppSettings(), new FakeUiDispatcher(), renderer);
        var path = harness.WriteFile("many.md", ManySectionsMarkdown());
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextShow = pageReady;

        var load = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => renderer.Renders.Count == 1 && harness.Surface.Shows.Count == 1);
        await renderer.Renders[0].FirstProduced.Task.WaitAsync(WaitTimeout);
        Assert.Empty(harness.Surface.Shows[0].Sections);
        pageReady.SetResult();
        await load;

        var show = harness.Surface.Shows[0];
        Assert.Equal(renderer.Renders[0].Produced, show.Sections.Count);
        Assert.True(show.Sections.Count >= ManySectionTopics, $"Only {show.Sections.Count} sections were shown.");
        Assert.Contains($"Topic {ManySectionTopics - 1}</h2>", show.Html);
        Assert.Equal(1.0, harness.ViewModel.LoadProgress);
    }

    [Fact]
    public async Task OpenPath_WhileTheFirstDocumentStillRenders_StopsThatRender_AndShowsTheSecondWhole()
    {
        var renderer = new ObservedDocumentRenderer();
        using var harness = new MainViewModelHarness(new AppSettings(), new FakeUiDispatcher(), renderer);
        var first = harness.WriteFile("many.md", ManySectionsMarkdown());
        var second = harness.WriteFile("second.md", OtherMarkdown);
        harness.Surface.HoldNextShow = new TaskCompletionSource();

        var firstLoad = harness.ViewModel.OpenPathAsync(first);
        await WaitUntilAsync(() => renderer.Renders.Count == 1);
        await renderer.Renders[0].FirstProduced.Task.WaitAsync(WaitTimeout);
        await harness.ViewModel.OpenPathAsync(second);
        await firstLoad;

        var stopped = renderer.Renders[0];
        Assert.True(stopped.Ended.Task.IsCompleted, "The first render was still running after its load ended.");
        Assert.True(stopped.Produced < ManySectionTopics, $"The first render ran on to {stopped.Produced} sections.");
        Assert.Empty(harness.Surface.Shows[0].Sections);
        Assert.Equal(renderer.Renders[1].Produced, harness.Surface.Shows[1].Sections.Count);
        Assert.Contains("Body.", harness.Surface.Shows[1].Html);
        Assert.Equal(new[] { "other", "target-here" }, harness.ViewModel.Outline.Select(item => item.Id));
    }

    [Fact]
    public async Task OpenPath_WhenTheSurfaceCannotShowAnything_StopsTheRenderItStarted()
    {
        var renderer = new ObservedDocumentRenderer();
        using var harness = new MainViewModelHarness(new AppSettings(), new FakeUiDispatcher(), renderer);
        var path = harness.WriteFile("many.md", ManySectionsMarkdown());
        harness.Surface.ClosedKind = BrowserProcessExited;

        await harness.ViewModel.OpenPathAsync(path);

        Assert.True(Assert.Single(renderer.Renders).Ended.Task.IsCompleted, "The render outlived the failed load.");
    }

    [Fact]
    public async Task DocumentTitleAndIsEmpty_FollowTheDocument()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        var changed = RecordPropertyChanges(viewModel);
        Assert.Equal("New tab", viewModel.DocumentTitle);
        Assert.True(viewModel.IsEmpty);

        await viewModel.OpenPathAsync(path);

        Assert.Equal("guide.md", viewModel.DocumentTitle);
        Assert.False(viewModel.IsEmpty);
        Assert.Contains(nameof(MainViewModel.DocumentTitle), changed);
        Assert.Contains(nameof(MainViewModel.IsEmpty), changed);
    }

    [Fact]
    public async Task OpenPath_TakesTheTabBeforeItsFirstAwait()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var other = harness.WriteFile("other.md", OtherMarkdown);
        var viewModel = harness.ViewModel;
        var pendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead = pendingRead;

        var loading = viewModel.OpenPathAsync(path);

        // Routing several paths back to back relies on a tab counting as busy before its read even starts.
        Assert.False(viewModel.IsEmpty);
        Assert.True(viewModel.Shows(path));
        Assert.True(viewModel.Shows(path.ToUpperInvariant()));
        Assert.False(viewModel.Shows(other));
        Assert.Null(viewModel.DocumentPath);

        pendingRead.SetResult(new DocumentSource(path, GuideMarkdown, FakeDocumentReader.EncodingName, GuideMarkdown.Length));
        await loading;

        Assert.True(viewModel.Shows(path));
        Assert.False(viewModel.IsLoading);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task FailedOpen_InAnEmptyTab_LeavesItEmpty()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        harness.Reader.Failure = new IOException("The file is locked.");

        await viewModel.OpenPathAsync(path);

        Assert.True(viewModel.HasError);
        Assert.True(viewModel.IsEmpty);
        Assert.False(viewModel.Shows(path));
    }

    [Fact]
    public void ShortcutsThisTabDoesNotOwn_AreForwardedToTheWindow()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        var forwarded = new List<(object? Sender, string Name)>();
        viewModel.WindowShortcutInvoked += (sender, name) => forwarded.Add((sender, name));

        harness.Surface.RaiseShortcut("closeTab");
        harness.Surface.RaiseShortcut("nextTab");
        harness.Surface.RaiseShortcut("previousTab");
        harness.Surface.RaiseShortcut("find");
        harness.Surface.RaiseShortcut("print");

        Assert.Equal(new[] { "closeTab", "nextTab", "previousTab" }, forwarded.Select(entry => entry.Name));
        Assert.All(forwarded, entry => Assert.Same(viewModel, entry.Sender));
        Assert.True(viewModel.IsFindOpen);
        Assert.Equal(0, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task Reload_WhenReadFails_KeepsCurrentDocumentAndShowsError()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(path);
        harness.Reader.Failure = new IOException("The file is locked.");

        await viewModel.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("Could not open \"guide.md\": The file is locked.", viewModel.ErrorMessage);
        Assert.True(viewModel.HasError);
        Assert.Equal(path, viewModel.DocumentPath);
        Assert.Equal(2, viewModel.Outline.Count);
        Assert.Single(harness.Surface.Shows);
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public void OpenRecent_WhenFileIsMissing_RemovesItAndShowsTheErrorHereWithoutARequest()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"cMdViewer-missing-{Guid.NewGuid():N}.md");
        using var harness = new MainViewModelHarness(new AppSettings { RecentFiles = [missing] });
        var viewModel = harness.ViewModel;
        var log = new OpenRequestLog();
        viewModel.OpenRequested += log.Record;

        viewModel.OpenRecentCommand.Execute(missing);

        Assert.Empty(harness.Settings.Current.RecentFiles);
        Assert.False(viewModel.HasRecentFiles);
        Assert.Equal($"Could not open \"{Path.GetFileName(missing)}\": The file could not be found.", viewModel.ErrorMessage);
        Assert.Null(viewModel.DocumentPath);
        Assert.Empty(log.Requests);
        Assert.Empty(harness.Surface.Shows);
    }

    [Fact]
    public void OpenRecent_WhenFileExists_RequestsTheOpenInsteadOfLoadingHere()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        var log = new OpenRequestLog();
        viewModel.OpenRequested += log.Record;

        viewModel.OpenRecentCommand.Execute(path);
        viewModel.OpenRecentCommand.Execute(string.Empty);

        log.AssertSingle(viewModel, [path]);
        Assert.Null(viewModel.DocumentPath);
        Assert.Empty(harness.Surface.Shows);
    }

    [Fact]
    public async Task Reload_KeepsScrollPositionAndFocusAndDoesNotAddHistory()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(path);

        await viewModel.ReloadCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Surface.Shows.Count);
        Assert.True(harness.Surface.Shows[1].KeepPosition);
        Assert.False(harness.History.CanGoBack);
        Assert.Equal(1, harness.Surface.FocusCount);
    }

    [Fact]
    public async Task FileChangedOnDisk_ReloadsKeepingScrollPosition()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(path);

        await File.WriteAllTextAsync(path, GuideMarkdown + "\n## Added\n");
        await WaitUntilAsync(() => harness.Surface.Shows.Count >= 2 && !viewModel.IsLoading);

        var reload = harness.Surface.Shows[^1];
        Assert.True(reload.KeepPosition);
        Assert.Equal(path, reload.Path);
        Assert.Contains(viewModel.Outline, item => item.Id == "added");
    }

    [Fact]
    public async Task BackAndForward_MoveThroughHistoryWithoutAddingEntries()
    {
        using var harness = new MainViewModelHarness();
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var viewModel = harness.ViewModel;
        Assert.False(viewModel.BackCommand.CanExecute(null));
        await viewModel.OpenPathAsync(first);
        await viewModel.OpenPathAsync(second);
        Assert.True(viewModel.BackCommand.CanExecute(null));
        Assert.False(viewModel.ForwardCommand.CanExecute(null));

        await viewModel.BackCommand.ExecuteAsync(null);

        Assert.Equal(first, viewModel.DocumentPath);
        Assert.False(viewModel.BackCommand.CanExecute(null));
        Assert.True(viewModel.ForwardCommand.CanExecute(null));

        await viewModel.ForwardCommand.ExecuteAsync(null);

        Assert.Equal(second, viewModel.DocumentPath);
        Assert.True(harness.History.CanGoBack);
        Assert.False(harness.History.CanGoForward);
    }

    [Fact]
    public async Task ActiveHeadingFromPage_SelectsOutlineItemWithoutScrolling()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        harness.Surface.RaiseActiveHeading("details");

        Assert.Equal("details", viewModel.SelectedHeading?.Id);
        Assert.Empty(harness.Surface.ScrolledTo);

        harness.Surface.RaiseActiveHeading("unknown");

        Assert.Null(viewModel.SelectedHeading);
    }

    [Fact]
    public async Task SelectingOutlineItem_ScrollsPageToHeading()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        viewModel.SelectedHeading = viewModel.Outline[1];

        Assert.Equal(new[] { "details" }, harness.Surface.ScrolledTo);
    }

    [Fact]
    public void ZoomCommands_StepThroughZoomLevelsAndPersist()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;

        viewModel.ZoomInCommand.Execute(null);

        Assert.Equal(110, viewModel.ZoomPercent);
        Assert.Equal("110%", viewModel.ZoomText);
        Assert.Equal(1.1, harness.Surface.ZoomFactor, ZoomPrecision);
        Assert.Equal(110, harness.Settings.Current.ZoomPercent);

        viewModel.ZoomOutCommand.Execute(null);
        viewModel.ZoomOutCommand.Execute(null);

        Assert.Equal(90, viewModel.ZoomPercent);
        Assert.Equal(90, harness.Settings.Current.ZoomPercent);

        viewModel.ZoomResetCommand.Execute(null);

        Assert.Equal(AppSettings.DefaultZoomPercent, viewModel.ZoomPercent);
        Assert.Equal(1.0, harness.Surface.ZoomFactor, ZoomPrecision);
    }

    [Fact]
    public void CtrlWheelFromPage_StepsZoom()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;

        harness.Surface.RaiseZoomStep(1);
        Assert.Equal(110, viewModel.ZoomPercent);

        harness.Surface.RaiseZoomStep(-1);
        harness.Surface.RaiseZoomStep(-1);
        Assert.Equal(90, viewModel.ZoomPercent);
        Assert.Equal(0.9, harness.Surface.ZoomFactor, ZoomPrecision);
        Assert.Equal(90, harness.Settings.Current.ZoomPercent);
    }

    [Fact]
    public void ZoomShortcutsFromPage_StepAndResetZoom()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;

        harness.Surface.RaiseShortcut("zoomIn");
        Assert.Equal(110, viewModel.ZoomPercent);

        harness.Surface.RaiseShortcut("zoomOut");
        harness.Surface.RaiseShortcut("zoomOut");
        Assert.Equal(90, viewModel.ZoomPercent);

        harness.Surface.RaiseShortcut("zoomReset");
        Assert.Equal(AppSettings.DefaultZoomPercent, viewModel.ZoomPercent);
    }

    [Fact]
    public void ZoomChangedInSettings_RefreshesZoomDisplay()
    {
        using var harness = new MainViewModelHarness();

        harness.Settings.Update(current => current with { ZoomPercent = 150 });

        Assert.Equal("150%", harness.ViewModel.ZoomText);
        Assert.Equal(1.5, harness.Surface.ZoomFactor, ZoomPrecision);
    }

    [Fact]
    public void CycleTheme_GoesSystemLightDarkSystemAndUpdatesButton()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        Assert.Equal(SymbolRegular.Desktop24, viewModel.ThemeSymbol);
        Assert.Equal("Theme: System — click to change", viewModel.ThemeToolTip);

        viewModel.CycleThemeCommand.Execute(null);
        Assert.Equal(ThemeMode.Light, harness.Settings.Current.Theme);
        Assert.Equal(SymbolRegular.WeatherSunny24, viewModel.ThemeSymbol);
        Assert.Equal("Theme: Light — click to change", viewModel.ThemeToolTip);

        viewModel.CycleThemeCommand.Execute(null);
        Assert.Equal(ThemeMode.Dark, harness.Settings.Current.Theme);
        Assert.Equal(SymbolRegular.WeatherMoon24, viewModel.ThemeSymbol);

        viewModel.CycleThemeCommand.Execute(null);
        Assert.Equal(ThemeMode.System, harness.Settings.Current.Theme);
        Assert.Equal(SymbolRegular.Desktop24, viewModel.ThemeSymbol);
    }

    [Fact]
    public void Appearance_IsPushedOnInitializeAndOnThemeOrFontChange()
    {
        using var harness = new MainViewModelHarness(new AppSettings { BodyFontFamily = "Georgia", CodeFontFamily = "Consolas", FontSize = 18 });
        var theme = harness.Theme;
        var appearances = harness.Surface.Appearances;
        Assert.Equal(new SurfaceAppearance(false, "Georgia", "Consolas", 18, theme.Accent, theme.Surface), Assert.Single(appearances));

        theme.IsDark = true;
        theme.Surface = Colors.Black;
        theme.RaiseChanged();

        Assert.Equal(2, appearances.Count);
        Assert.True(appearances[^1].IsDark);
        Assert.Equal(Colors.Black, appearances[^1].Background);

        harness.Settings.Update(current => current with { FontSize = 20, CodeFontFamily = "Cascadia Mono" });

        Assert.Equal(3, appearances.Count);
        Assert.Equal(20, appearances[^1].FontSize);
        Assert.Equal("Cascadia Mono", appearances[^1].CodeFont);

        harness.Settings.Update(current => current with { ZoomPercent = 150 });

        Assert.Equal(3, appearances.Count);
    }

    [Fact]
    public void Find_SearchesAsYouTypeAndReportsStatus()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        var surface = harness.Surface;

        viewModel.ToggleFindCommand.Execute(null);
        viewModel.FindText = "text";

        Assert.True(viewModel.IsFindOpen);
        Assert.Equal(new[] { "text" }, surface.FindTerms);

        surface.RaiseFindState(new FindState(0, 0));
        Assert.Equal("No results", viewModel.FindStatus);

        surface.RaiseFindState(new FindState(5, 2));
        Assert.Equal("2 of 5", viewModel.FindStatus);

        surface.RaiseFindState(new FindState(5, 0));
        Assert.Equal("5 results", viewModel.FindStatus);

        viewModel.FindNextCommand.Execute(null);
        viewModel.FindPreviousCommand.Execute(null);
        Assert.Equal(1, surface.FindNextCount);
        Assert.Equal(1, surface.FindPreviousCount);

        viewModel.FindText = string.Empty;
        Assert.Equal(1, surface.StopFindCount);
        Assert.Equal(string.Empty, viewModel.FindStatus);
    }

    [Fact]
    public void ClosingFind_StopsSearchRefocusesPageAndReopeningSearchesAgain()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        var surface = harness.Surface;
        Assert.False(viewModel.CloseFindCommand.CanExecute(null));
        viewModel.ToggleFindCommand.Execute(null);
        viewModel.FindText = "x";
        surface.RaiseFindState(new FindState(3, 1));
        Assert.True(viewModel.CloseFindCommand.CanExecute(null));

        viewModel.CloseFindCommand.Execute(null);

        Assert.False(viewModel.IsFindOpen);
        Assert.Equal(1, surface.StopFindCount);
        Assert.Equal(1, surface.FocusCount);
        Assert.Equal(string.Empty, viewModel.FindStatus);

        viewModel.ToggleFindCommand.Execute(null);
        Assert.Equal(new[] { "x", "x" }, surface.FindTerms);

        viewModel.ToggleFindCommand.Execute(null);
        Assert.False(viewModel.IsFindOpen);
        Assert.Equal(2, surface.StopFindCount);
    }

    [Theory]
    [InlineData("zoomIn", 150)]
    [InlineData("zoomOut", 110)]
    [InlineData("zoomReset", 100)]
    public void ZoomShortcuts_ChangeZoom(string name, int expected)
    {
        using var harness = new MainViewModelHarness(new AppSettings { ZoomPercent = 125 });

        harness.Surface.RaiseShortcut(name);

        Assert.Equal(expected, harness.ViewModel.ZoomPercent);
    }

    [Fact]
    public async Task Shortcuts_DispatchToTheMatchingCommands()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        var surface = harness.Surface;
        await viewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        surface.RaiseShortcut("settings");
        surface.RaiseShortcut("print");
        surface.RaiseShortcut("toggleOutline");
        surface.RaiseShortcut("find");
        harness.Ui.Drain();
        await WaitUntilAsync(() => harness.Windows.SettingsShownCount == 1);

        Assert.Equal(1, surface.PrintCount);
        Assert.False(viewModel.ShowOutline);
        Assert.False(harness.Settings.Current.ShowOutline);
        Assert.True(viewModel.IsFindOpen);

        surface.RaiseShortcut("escape");
        surface.RaiseShortcut("not-a-shortcut");

        Assert.False(viewModel.IsFindOpen);
    }

    [Fact]
    public async Task NavigationShortcuts_RequestAnOpenReloadAndMoveThroughHistory()
    {
        using var harness = new MainViewModelHarness();
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var picked = harness.WriteFile("picked.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        var surface = harness.Surface;
        var log = new OpenRequestLog();
        viewModel.OpenRequested += log.Record;
        await viewModel.OpenPathAsync(first);
        await viewModel.OpenPathAsync(second);
        harness.Dialogs.NextPick = picked;

        surface.RaiseShortcut("open");
        harness.Ui.Drain();
        await WaitUntilAsync(() => log.Requests.Count == 1);

        log.AssertSingle(viewModel, [picked]);
        Assert.Equal(second, viewModel.DocumentPath);

        surface.RaiseShortcut("back");
        await WaitUntilAsync(() => viewModel.DocumentPath == first && !viewModel.IsLoading);

        surface.RaiseShortcut("forward");
        await WaitUntilAsync(() => viewModel.DocumentPath == second && !viewModel.IsLoading);

        surface.RaiseShortcut("reload");
        await WaitUntilAsync(() => surface.Shows.Count == 5 && !viewModel.IsLoading);

        Assert.True(surface.Shows[^1].KeepPosition);
    }

    [Fact]
    public void Shortcut_ForUnavailableCommand_IsIgnored()
    {
        using var harness = new MainViewModelHarness();

        harness.Surface.RaiseShortcut("print");
        harness.Surface.RaiseShortcut("reload");
        harness.Surface.RaiseShortcut("back");

        Assert.Equal(0, harness.Surface.PrintCount);
        Assert.Empty(harness.Surface.Shows);
    }

    [Fact]
    public async Task RelativeMarkdownLink_OpensInAppAndScrollsToFragment()
    {
        using var harness = new MainViewModelHarness();
        var guide = harness.WriteFile("guide.md", GuideMarkdown);
        var other = harness.WriteFile(Path.Combine("docs", "other file.md"), OtherMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(guide);

        harness.Surface.RaiseLink("docs/other%20file.md#target-here");
        await WaitUntilAsync(() => viewModel.DocumentPath == other && !viewModel.IsLoading);

        Assert.Equal("target-here", harness.Surface.ScrolledTo[^1]);
        Assert.True(harness.History.CanGoBack);
        Assert.Empty(harness.Launcher.OpenedUris);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task FragmentLinkToCurrentDocument_ScrollsWithoutReloading()
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        harness.Surface.RaiseLink("guide.md#details");

        Assert.Equal(new[] { "details" }, harness.Surface.ScrolledTo);
        Assert.Single(harness.Surface.Shows);
    }

    [Theory]
    [InlineData("https://example.com/page#part")]
    [InlineData("http://example.com/")]
    [InlineData("mailto:someone@example.com")]
    public async Task WebAndMailLinks_OpenThroughLauncher(string href)
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        harness.Surface.RaiseLink(href);

        Assert.Equal(new Uri(href), Assert.Single(harness.Launcher.OpenedUris));
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Single(harness.Surface.Shows);
    }

    [Fact]
    public async Task LinkToNonMarkdownFile_ShowsErrorAndNeverLaunches()
    {
        using var harness = new MainViewModelHarness();
        var guide = harness.WriteFile("guide.md", GuideMarkdown);
        var program = harness.WriteFile("setup.exe", "MZ");
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(guide);

        harness.Surface.RaiseLink("setup.exe");

        Assert.Equal("Can't open link: setup.exe", viewModel.ErrorMessage);

        harness.Surface.RaiseLink(new Uri(program).AbsoluteUri);

        Assert.StartsWith("Can't open link: file:", viewModel.ErrorMessage);
        Assert.Empty(harness.Launcher.OpenedUris);
        Assert.Equal(guide, viewModel.DocumentPath);
        Assert.Single(harness.Surface.Shows);
    }

    [Fact]
    public async Task LinkToMissingMarkdownFile_ShowsError()
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        harness.Surface.RaiseLink("missing.md");

        Assert.Equal("Can't open link: missing.md", harness.ViewModel.ErrorMessage);
        Assert.Equal(new[] { Path.Combine(harness.Folder, "missing.md") }, harness.Files.Probed);
        Assert.Single(harness.Surface.Shows);
    }

    [Fact]
    public async Task LinkRefusedByLauncher_ShowsError()
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));
        harness.Launcher.AcceptsUris = false;

        harness.Surface.RaiseLink("ftp://example.com/file.md");

        Assert.Equal("Can't open link: ftp://example.com/file.md", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public void DroppedFiles_RequestEveryExistingFileInOrder()
    {
        using var harness = new MainViewModelHarness();
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var missing = Path.Combine(harness.Folder, "missing.md");
        var viewModel = harness.ViewModel;
        var log = new OpenRequestLog();
        viewModel.OpenRequested += log.Record;

        harness.Surface.RaiseFilesDropped([missing, harness.Folder, second, first]);

        log.AssertSingle(viewModel, [second, first]);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Empty(harness.Surface.Shows);
    }

    [Fact]
    public async Task DroppedItems_WithoutAnyFile_ShowErrorAndRequestNothing()
    {
        using var harness = new MainViewModelHarness();
        var log = new OpenRequestLog();
        harness.ViewModel.OpenRequested += log.Record;

        await harness.ViewModel.OpenDroppedAsync([harness.Folder]);

        Assert.True(harness.ViewModel.HasError);
        Assert.Empty(log.Requests);
        Assert.Empty(harness.Surface.Shows);
    }

    [Fact]
    public void ScriptFailure_IsShownTruncatedAndCanBeDismissed()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;

        harness.Surface.RaiseScriptFailed(new string('x', LongScriptErrorLength));

        Assert.True(viewModel.HasError);
        Assert.True(viewModel.ErrorMessage!.Length < MaxShownErrorLength);
        Assert.EndsWith("…", viewModel.ErrorMessage);

        viewModel.DismissErrorCommand.Execute(null);

        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task DocumentCommands_AreDisabledWithoutDocumentAndRouteToServicesWithOne()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        Assert.False(viewModel.ReloadCommand.CanExecute(null));
        Assert.False(viewModel.ShowInFolderCommand.CanExecute(null));
        Assert.False(viewModel.PrintCommand.CanExecute(null));

        await viewModel.OpenPathAsync(path);
        viewModel.ShowInFolderCommand.Execute(null);
        viewModel.PrintCommand.Execute(null);
        viewModel.OpenSettingsCommand.Execute(null);
        harness.Ui.Drain();
        await WaitUntilAsync(() => harness.Windows.SettingsShownCount == 1);

        Assert.True(viewModel.ReloadCommand.CanExecute(null));
        Assert.Equal(new[] { path }, harness.Launcher.ShownInFolder);
        Assert.Equal(1, harness.Surface.PrintCount);
        Assert.Equal(1, harness.Windows.SettingsShownCount);
    }

    [Fact]
    public async Task OpenAbout_ShowsTheAboutWindowOnce_AndNeverStacksItOnAnotherDialog()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        Assert.True(viewModel.OpenAboutCommand.CanExecute(null));

        viewModel.OpenAboutCommand.Execute(null);
        viewModel.OpenSettingsCommand.Execute(null);

        // The settings request came while the About window was still pending, so only one dialog opens.
        Assert.Equal(0, harness.Windows.AboutShownCount);
        harness.Ui.Drain();
        await WaitUntilAsync(() => harness.Windows.AboutShownCount == 1);

        Assert.Equal(1, harness.Windows.AboutShownCount);
        Assert.Equal(0, harness.Windows.SettingsShownCount);
    }

    [Fact]
    public async Task OpenFile_RequestsThePickedFileAndNothingWhenCancelled()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        var log = new OpenRequestLog();
        viewModel.OpenRequested += log.Record;

        var cancelled = viewModel.OpenFileCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.Dialogs.PickCount);
        harness.Ui.Drain();
        await cancelled;

        Assert.Equal(1, harness.Dialogs.PickCount);
        Assert.Empty(log.Requests);

        harness.Dialogs.NextPick = path;
        var picked = viewModel.OpenFileCommand.ExecuteAsync(null);
        harness.Ui.Drain();
        await picked;

        log.AssertSingle(viewModel, [path]);
        Assert.Null(viewModel.DocumentPath);
        Assert.Empty(harness.Surface.Shows);
    }

    [Fact]
    public void ToggleOutline_PersistsVisibility()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        Assert.True(viewModel.ShowOutline);

        viewModel.ToggleOutlineCommand.Execute(null);

        Assert.False(viewModel.ShowOutline);
        Assert.False(harness.Settings.Current.ShowOutline);

        harness.Settings.Update(current => current with { ShowOutline = true });

        Assert.True(viewModel.ShowOutline);
    }

    [Fact]
    public async Task Dispose_UnsubscribesAndStopsReacting()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));
        var appearanceCount = harness.Surface.Appearances.Count;

        viewModel.Dispose();
        harness.Settings.Update(current => current with { ZoomPercent = 200, FontSize = 30 });

        Assert.False(harness.Surface.HasSubscribers);
        Assert.False(harness.Theme.HasSubscribers);
        Assert.Equal(AppSettings.DefaultZoomPercent, viewModel.ZoomPercent);
        Assert.Equal(1.0, harness.Surface.ZoomFactor, ZoomPrecision);
        Assert.Equal(appearanceCount, harness.Surface.Appearances.Count);
    }

    [Fact]
    public async Task DialogShortcutsFromPage_WaitUntilTheSurfaceCallbackHasReturned()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var log = new OpenRequestLog();
        harness.ViewModel.OpenRequested += log.Record;
        harness.Dialogs.NextPick = path;

        harness.Surface.RaiseShortcut("open");
        harness.Surface.RaiseShortcut("settings");

        Assert.Equal(0, harness.Dialogs.PickCount);
        Assert.Equal(0, harness.Windows.SettingsShownCount);
        Assert.Equal(1, harness.Ui.PendingYields);

        harness.Ui.Drain();
        await WaitUntilAsync(() => log.Requests.Count == 1);

        // The second shortcut arrived while the first dialog was still pending, so it never stacks a second dialog.
        Assert.Equal(1, harness.Dialogs.PickCount);
        Assert.Equal(0, harness.Windows.SettingsShownCount);

        harness.Surface.RaiseShortcut("settings");
        harness.Ui.Drain();
        await WaitUntilAsync(() => harness.Windows.SettingsShownCount == 1);
    }

    [Fact]
    public async Task Back_WhenTheLoadFails_LeavesHistoryAndDocumentWhereTheyWere()
    {
        using var harness = new MainViewModelHarness();
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(first);
        await viewModel.OpenPathAsync(second);
        harness.Reader.Failure = new IOException("The file is locked.");

        await viewModel.BackCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasError);
        Assert.Equal(second, viewModel.DocumentPath);
        Assert.Equal(second, harness.History.Current);
        Assert.True(viewModel.BackCommand.CanExecute(null));
        Assert.False(viewModel.ForwardCommand.CanExecute(null));

        harness.Reader.Failure = null;
        await viewModel.BackCommand.ExecuteAsync(null);

        Assert.Equal(first, viewModel.DocumentPath);
        Assert.Equal(first, harness.History.Current);
        Assert.True(viewModel.ForwardCommand.CanExecute(null));
    }

    [Fact]
    public async Task SupersededLoad_ThatFailsLate_LeavesNoError()
    {
        using var harness = new MainViewModelHarness();
        var first = harness.WriteFile("first.md", GuideMarkdown);
        var second = harness.WriteFile("second.md", OtherMarkdown);
        var viewModel = harness.ViewModel;
        var pendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead = pendingRead;

        var firstLoad = viewModel.OpenPathAsync(first);
        await viewModel.OpenPathAsync(second);
        pendingRead.SetException(new IOException("The share went away."));
        await firstLoad;

        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(second, viewModel.DocumentPath);
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public async Task FileChangedOnDisk_WhileAnotherDocumentOpens_DoesNotCancelThatOpen()
    {
        using var harness = new MainViewModelHarness();
        var current = harness.WriteFile("current.md", GuideMarkdown);
        var next = harness.WriteFile("next.md", OtherMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(current);
        var pendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead = pendingRead;
        var opening = viewModel.OpenPathAsync(next);
        var runsBeforeChange = harness.Ui.RunCount;

        await File.WriteAllTextAsync(current, GuideMarkdown + "\n## Added\n");
        await WaitUntilAsync(() => harness.Ui.RunCount > runsBeforeChange);

        Assert.True(viewModel.IsLoading);
        Assert.Single(harness.Surface.Shows);

        pendingRead.SetResult(new DocumentSource(next, OtherMarkdown, FakeDocumentReader.EncodingName, OtherMarkdown.Length));
        await opening;

        Assert.Equal(next, viewModel.DocumentPath);
        Assert.Equal(2, harness.Surface.Shows.Count);
        Assert.False(harness.Surface.Shows[^1].Token.IsCancellationRequested);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public void ShowFind_WhenAlreadyOpen_RefocusesTheBoxInsteadOfClosing()
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        var focusRequests = 0;
        viewModel.FindFocusRequested += (_, _) => focusRequests++;

        viewModel.ShowFindCommand.Execute(null);
        viewModel.ShowFindCommand.Execute(null);
        harness.Surface.RaiseShortcut("find");

        Assert.True(viewModel.IsFindOpen);
        Assert.Equal(3, focusRequests);

        viewModel.ToggleFindCommand.Execute(null);

        Assert.False(viewModel.IsFindOpen);
        Assert.Equal(3, focusRequests);
    }

    [Fact]
    public async Task RenderProcessCrash_ReloadsTheDocumentInPlaceAndExplains()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(path);

        harness.Surface.RaiseProcessFailed(new SurfaceProcessFailure(RenderProcessExited, true));
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 2 && !viewModel.IsLoading);

        Assert.True(harness.Surface.Shows[1].KeepPosition);
        Assert.Equal(path, harness.Surface.Shows[1].Path);
        Assert.Equal($"The reading view stopped unexpectedly ({RenderProcessExited}) and was restarted.", viewModel.ErrorMessage);
        Assert.False(harness.History.CanGoBack);
    }

    [Fact]
    public async Task BrowserProcessExit_EndsTheLoadAndAsksForARestart()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        harness.Surface.HoldNextShow = new TaskCompletionSource();
        var loading = viewModel.OpenPathAsync(path);
        Assert.True(viewModel.IsLoading);

        harness.Surface.RaiseProcessFailed(new SurfaceProcessFailure(BrowserProcessExited, false));
        await loading;

        Assert.False(viewModel.IsLoading);
        Assert.Equal($"The reading view closed unexpectedly ({BrowserProcessExited}). Restart cMdViewer to keep reading.", viewModel.ErrorMessage);
        Assert.Single(harness.Surface.Shows);
    }

    [Theory]
    [InlineData(@"\\evil-host.invalid\share\doc.md")]
    [InlineData("//evil-host.invalid/share/doc.md")]
    [InlineData("file://evil-host.invalid/share/doc.md")]
    public async Task LinkToAnotherServer_IsRefusedBeforeAnyLookup(string href)
    {
        using var harness = new MainViewModelHarness();
        var viewModel = harness.ViewModel;
        await viewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        harness.Surface.RaiseLink(href);

        Assert.Equal("Can't open link: " + href, viewModel.ErrorMessage);
        Assert.Empty(harness.Files.Probed);
        Assert.Single(harness.Surface.Shows);
        Assert.Empty(harness.Launcher.OpenedUris);
    }

    [Fact]
    public async Task OpenAfterBrowserProcessExit_FailsAtOnceWithTheRestartMessage()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var viewModel = harness.ViewModel;
        harness.Surface.ClosedKind = BrowserProcessExited;

        await viewModel.OpenPathAsync(path).WaitAsync(WaitTimeout);

        Assert.False(viewModel.IsLoading);
        Assert.Equal($"The reading view closed unexpectedly ({BrowserProcessExited}). Restart cMdViewer to keep reading.", viewModel.ErrorMessage);
        Assert.Contains(path, harness.Settings.Current.RecentFiles);
    }

    [Theory]
    [InlineData(@"C:\docs\other.md", @"C:\docs\guide.md", true)]
    [InlineData(@"C:\docs\other.md", @"\\server\share\guide.md", true)]
    [InlineData(@"\\server\share\docs\other.md", @"\\server\share\guide.md", true)]
    [InlineData(@"\\SERVER\Share\other.md", @"\\server\share\docs\guide.md", true)]
    [InlineData("//server/share/other.md", @"\\server\share\guide.md", true)]
    [InlineData(@"\\server\share\other.md", @"C:\docs\guide.md", false)]
    [InlineData(@"\\server\other\other.md", @"\\server\share\guide.md", false)]
    [InlineData(@"\\elsewhere\share\other.md", @"\\server\share\guide.md", false)]
    [InlineData(@"\\?\UNC\elsewhere\share\other.md", @"\\server\share\guide.md", false)]
    [InlineData(@"\\server\share\other.md", null, false)]
    public void LinkTargets_OnlyProbeNetworkPathsOnTheCurrentDocumentsShare(string target, string? current, bool expected)
    {
        Assert.Equal(expected, MainLinkTargets.MayProbe(target, current));
    }

    private static List<string?> RecordPropertyChanges(INotifyPropertyChanged source)
    {
        var names = new List<string?>();
        source.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    private static string ManySectionsMarkdown()
    {
        var paragraph = string.Concat(Enumerable.Repeat(FillerParagraph, FillerRepeats)) + "\n\n";
        var topic = string.Concat(Enumerable.Repeat(paragraph, ParagraphsPerTopic));
        return string.Concat(Enumerable.Range(0, ManySectionTopics).Select(index => $"## Topic {index}\n\n{topic}"));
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
}
