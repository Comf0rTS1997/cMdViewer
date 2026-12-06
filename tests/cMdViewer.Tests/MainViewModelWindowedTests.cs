using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using static cMdViewer.Tests.WindowedViewModelWaits;

namespace cMdViewer.Tests;

/// <summary>Documents above the threshold are shown a window at a time: first chunk, chunks on request, outline from the index, anchors and reloads.</summary>
[Collection(WpfCollection.Name)]
public sealed class MainViewModelWindowedTests : IDisposable
{
    private const string LargeFileSuffix = " · large file, loaded on demand";
    private const string AnchorHeading = "section-60";
    private const string AnchorNotes = "notes-57";
    private const int FarChunk = 30;
    private const int ChunkBeyondTheEnd = 1000;
    private const double SettleMilliseconds = 300;

    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(SettleMilliseconds);

    private readonly WpfAppFixture wpf;

    public MainViewModelWindowedTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
    }

    [Fact]
    public Task TheThreshold_DecidesTheLoadPath_AtExactlyTheTextLength() => wpf.RunAsync(async () =>
    {
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SmallSectionCount);
        var atThreshold = new MainWindowedLoadPolicy(text.Length, WindowedViewModelDocument.LiveBudgetChars, TimeSpan.Zero);
        var belowThreshold = new MainWindowedLoadPolicy(text.Length - 1, WindowedViewModelDocument.LiveBudgetChars, TimeSpan.Zero);

        using (var classic = new WindowedViewModelHarness(atThreshold))
        {
            await classic.ViewModel.OpenPathAsync(classic.Harness.WriteFile("classic.md", text));

            Assert.Empty(classic.Surface.WindowedBegins);
            Assert.Single(classic.Surface.Shows);
            Assert.False(classic.ViewModel.IsWindowed);
            Assert.False(classic.ViewModel.IsIndexing);
            Assert.DoesNotContain("large file", classic.ViewModel.StatusDetails);
        }

        using var windowed = new WindowedViewModelHarness(belowThreshold);
        await windowed.ViewModel.OpenPathAsync(windowed.Harness.WriteFile("windowed.md", text));

        Assert.Single(windowed.Surface.WindowedBegins);
        Assert.Empty(windowed.Surface.Shows);
        Assert.True(windowed.ViewModel.IsWindowed);
    });

    [Fact]
    public Task AWindowedLoad_PostsTheFirstChunkBeforeThePageAsks_AndEndsLoadingWhenThePageIsReady() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var path = harness.Harness.WriteFile("big.md", text);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;

        var open = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1);

        var first = harness.Surface.ShownChunks[0];
        Assert.Equal(0, first.Index);
        Assert.Equal(harness.Surface.CurrentGeneration, first.Generation);
        Assert.Equal(reference.ChunkHtml[0], first.Html);
        Assert.True(harness.ViewModel.IsLoading);
        Assert.False(harness.ViewModel.IsIndexing);

        pageReady.SetResult();
        await open;

        Assert.False(harness.ViewModel.IsLoading);
        Assert.Equal(1.0, harness.ViewModel.LoadProgress);
        Assert.True(harness.ViewModel.IsWindowed);
        Assert.EndsWith(LargeFileSuffix, harness.ViewModel.StatusDetails);
        Assert.Empty(harness.Surface.Shows);
        var layout = Assert.Single(harness.Surface.WindowedBegins).Layout;
        Assert.Equal(text.Length, layout.ChunkChars.Sum());
        Assert.Equal(reference.ChunkCount, layout.ChunkChars.Count);
        Assert.Equal(WindowedViewModelDocument.LiveBudgetChars, layout.BudgetChars);
        Assert.Null(layout.AnchorChunk);
        Assert.Null(layout.AnchorId);
    });

    [Fact]
    public Task RequestedChunks_AreAnsweredInTheOrderAsked_WithTheHtmlOfThatChunk() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        await harness.OpenAndIndexAsync(text);
        var generation = harness.Surface.CurrentGeneration;
        int[] asked = [7, 2, FarChunk, 1, 0];

        harness.Surface.RaiseChunksRequested(new ChunkRequest(generation, asked));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1 + asked.Length);

        var answers = harness.Surface.ShownChunks.Skip(1).ToList();
        Assert.Equal(asked, answers.Select(answer => answer.Index));
        Assert.All(answers, answer => Assert.Equal(generation, answer.Generation));
        Assert.All(answers, answer => Assert.Equal(reference.ChunkHtml[answer.Index], answer.Html));
    });

    [Fact]
    public Task EveryChunkRequested_TogetherMakeTheHtmlOfTheFullRender() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        await harness.OpenAndIndexAsync(text);

        harness.Surface.RaiseChunksRequested(new ChunkRequest(harness.Surface.CurrentGeneration, [.. Enumerable.Range(0, reference.ChunkCount).Reverse()]));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1 + reference.ChunkCount);

        var html = harness.Surface.ShownChunks.Skip(1).OrderBy(answer => answer.Index).Select(answer => answer.Html);
        Assert.Equal(reference.FullHtml, string.Concat(html));
    });

    [Fact]
    public Task ARequestOfAnOlderLoad_IsIgnored() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        var generation = harness.Surface.CurrentGeneration;

        harness.Surface.RaiseChunksRequested(new ChunkRequest(generation - 1, [5]));
        harness.Surface.RaiseChunksRequested(new ChunkRequest(generation + 1, [5]));
        harness.Surface.RaiseChunksRequested(new ChunkRequest(generation, [6]));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 2);

        Assert.Equal(6, harness.Surface.ShownChunks[1].Index);
    });

    [Fact]
    public Task AChunkAfterTheFirst_WaitsForThePass_ThatStartsWhenThePageIsReady() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var path = harness.WriteDocument("big.md", WindowedViewModelDocument.SectionCount);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;
        var open = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1);

        harness.Surface.RaiseChunksRequested(new ChunkRequest(harness.Surface.CurrentGeneration, [3]));
        await Task.Delay(Settle);

        Assert.Single(harness.Surface.ShownChunks);

        pageReady.SetResult();
        await open;
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 2);

        Assert.Equal(3, harness.Surface.ShownChunks[1].Index);
    });

    [Fact]
    public Task AChunkThatCannotBeRendered_IsAnsweredWithAnEscapedNotice_AndReported() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        var reference = await WindowedViewModelReference.CreateAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));

        harness.Surface.RaiseChunksRequested(new ChunkRequest(harness.Surface.CurrentGeneration, [ChunkBeyondTheEnd, 1]));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 3);

        var failed = harness.Surface.ShownChunks[1];
        Assert.Equal(ChunkBeyondTheEnd, failed.Index);
        Assert.Contains("diagram-error", failed.Html);
        Assert.Contains("could not be shown", failed.Html);
        Assert.Contains("&#39;", failed.Html);
        Assert.DoesNotContain("'", failed.Html);
        Assert.Equal(reference.ChunkHtml[1], harness.Surface.ShownChunks[2].Html);
        Assert.StartsWith("Part of the document could not be shown", harness.ViewModel.ErrorMessage);
    });

    [Fact]
    public Task TheOutline_FillsCompletely_InDocumentOrder_WithTheIdsOfTheFullRender() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);

        await harness.OpenAndIndexAsync(text);
        await WaitUntilAsync(() => harness.ViewModel.Outline.Count == reference.Headings.Count);

        Assert.Equal(reference.Headings.Select(heading => heading.Id), harness.ViewModel.Outline.Select(item => item.Id));
        Assert.Equal(reference.Headings.Select(heading => heading.Level), harness.ViewModel.Outline.Select(item => item.Level));
        Assert.Null(harness.ViewModel.ErrorMessage);
        harness.Surface.RaiseActiveHeading(AnchorHeading);
        Assert.Equal(AnchorHeading, harness.ViewModel.SelectedHeading?.Id);
    });

    [Fact]
    public Task AnchorMissing_ScrollsThroughTheChunkOfTheHeading_AndIgnoresWhatIsNotThere() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        await harness.OpenAndIndexAsync(text);
        var generation = harness.Surface.CurrentGeneration;

        harness.Surface.RaiseAnchorMissing(new AnchorRequest(generation, "no-such-heading"));
        harness.Surface.RaiseAnchorMissing(new AnchorRequest(generation + 1, AnchorNotes));
        harness.Surface.RaiseAnchorMissing(new AnchorRequest(generation, AnchorNotes));
        await WaitUntilAsync(() => harness.Surface.ChunkScrolls.Count == 1);
        await Task.Delay(Settle);

        var scroll = Assert.Single(harness.Surface.ChunkScrolls);
        Assert.Equal(new SurfaceChunkScroll(generation, reference.ChunkOf(AnchorNotes), AnchorNotes), scroll);
        Assert.Empty(harness.Surface.ScrolledTo);
        Assert.Null(harness.ViewModel.ErrorMessage);
    });

    [Fact]
    public Task AnchorMissing_ForAHeadingThePassHasNotReached_WaitsForIt() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        var path = harness.Harness.WriteFile("big.md", text);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;
        var open = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1);

        harness.Surface.RaiseAnchorMissing(new AnchorRequest(harness.Surface.CurrentGeneration, AnchorNotes));
        await Task.Delay(Settle);
        Assert.Empty(harness.Surface.ChunkScrolls);

        pageReady.SetResult();
        await open;
        await WaitUntilAsync(() => harness.Surface.ChunkScrolls.Count == 1);

        Assert.Equal(reference.ChunkOf(AnchorNotes), harness.Surface.ChunkScrolls[0].Chunk);
    });

    [Fact]
    public Task SelectingAnOutlineHeading_ScrollsThroughItsChunk_ButScrollSpyDoesNot() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        await harness.OpenAndIndexAsync(text);
        await WaitUntilAsync(() => harness.ViewModel.Outline.Count == reference.Headings.Count);
        var target = harness.ViewModel.Outline.Single(item => item.Id == AnchorHeading);

        harness.ViewModel.SelectedHeading = target;

        var scroll = Assert.Single(harness.Surface.ChunkScrolls);
        Assert.Equal(new SurfaceChunkScroll(harness.Surface.CurrentGeneration, reference.ChunkOf(AnchorHeading), AnchorHeading), scroll);
        Assert.Empty(harness.Surface.ScrolledTo);

        harness.Surface.RaiseActiveHeading(AnchorNotes);

        Assert.Equal(AnchorNotes, harness.ViewModel.SelectedHeading?.Id);
        Assert.Single(harness.Surface.ChunkScrolls);
    });

    [Fact]
    public Task Indexing_ReportsItsProgress_ThenClearsTheState() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var path = harness.WriteDocument("big.md", WindowedViewModelDocument.SectionCount);
        var changes = new List<string>();
        var texts = new List<string>();
        var progress = new List<double>();
        harness.ViewModel.PropertyChanged += (_, e) => RecordIndexState(harness.ViewModel, e, changes, texts, progress);

        await harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => !harness.ViewModel.IsIndexing && harness.ViewModel.IndexProgress == 1.0);

        // The bar passes from loading to indexing without a gap, and indexing outlives the load.
        Assert.Equal(new[] { "IsLoading:True", "IsIndexing:True", "IsLoading:False", "IsIndexing:False" }, changes);
        Assert.NotEmpty(texts);
        Assert.All(texts, text => Assert.Matches(new Regex(@"^Indexing for search… \d+%$"), text));
        Assert.Equal(progress.OrderBy(value => value), progress);
        Assert.Equal(1.0, progress[^1]);
        Assert.Equal(string.Empty, harness.ViewModel.IndexStatusText);
        Assert.False(harness.ViewModel.IsProgressVisible);
    });

    [Fact]
    public Task TheProgressBar_ShowsLoadingFirst_AndIndexingAfterIt() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var path = harness.WriteDocument("big.md", WindowedViewModelDocument.SectionCount);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;

        var open = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => harness.Surface.WindowedBegins.Count == 1);

        Assert.True(harness.ViewModel.IsProgressVisible);
        Assert.Equal("Loading document", harness.ViewModel.ProgressDescription);
        Assert.Equal(harness.ViewModel.LoadProgress, harness.ViewModel.ProgressValue);

        pageReady.SetResult();
        await open;

        // Whether indexing is still running or already done, the bar is no longer the loading one.
        Assert.False(harness.ViewModel.IsLoading);
        Assert.Equal("Indexing document for search", harness.ViewModel.ProgressDescription);
        Assert.Equal(harness.ViewModel.IndexProgress, harness.ViewModel.ProgressValue);
    });

    [Fact]
    public Task AReload_OpensAtTheHeadingTheReaderWasAt_AndTheFirstChunkIsNotPushed() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var text = WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount);
        var reference = await WindowedViewModelReference.CreateAsync(text);
        await harness.OpenAndIndexAsync(text);
        await WaitUntilAsync(() => harness.ViewModel.Outline.Count == reference.Headings.Count);
        harness.Surface.RaiseActiveHeading(AnchorHeading);
        var anchorChunk = reference.ChunkOf(AnchorHeading);
        Assert.True(anchorChunk > 0);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;

        var reload = harness.ViewModel.ReloadCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => harness.Surface.WindowedBegins.Count == 2);

        var begin = harness.Surface.WindowedBegins[1];
        Assert.True(begin.KeepPosition);
        Assert.Equal(anchorChunk, begin.Layout.AnchorChunk);
        Assert.Equal(AnchorHeading, begin.Layout.AnchorId);
        Assert.Single(harness.Surface.ShownChunks);

        // The page is only ready once the anchor's chunk is in, and that chunk needs the heading ids of the pass.
        harness.Surface.RaiseChunksRequested(new ChunkRequest(harness.Surface.CurrentGeneration, [anchorChunk]));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 2);
        Assert.Equal(anchorChunk, harness.Surface.ShownChunks[1].Index);
        Assert.Equal(reference.ChunkHtml[anchorChunk], harness.Surface.ShownChunks[1].Html);

        pageReady.SetResult();
        await reload;
    });

    [Fact]
    public Task AReloadWithoutAReadingPlace_OpensAtTheTop() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));

        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);

        var begin = harness.Surface.WindowedBegins[1];
        Assert.Null(begin.Layout.AnchorChunk);
        Assert.Null(begin.Layout.AnchorId);
        Assert.Equal(0, harness.Surface.ShownChunks[1].Index);
    });

    [Fact]
    public Task ADocumentThatShrinksBelowTheThreshold_ReloadsThroughTheClassicPath_AndOneThatGrowsGoesWindowed() => wpf.RunAsync(async () =>
    {
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero));
        var path = await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        File.WriteAllText(path, WindowedViewModelDocument.Build(WindowedViewModelDocument.SmallSectionCount));

        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);

        Assert.Single(harness.Surface.Shows);
        Assert.False(harness.ViewModel.IsWindowed);
        Assert.False(harness.ViewModel.IsIndexing);
        Assert.DoesNotContain("large file", harness.ViewModel.StatusDetails);
        Assert.Equal(2 * WindowedViewModelDocument.SmallSectionCount, harness.ViewModel.Outline.Count);
        harness.Surface.RaiseActiveHeading("notes");
        Assert.Empty(harness.Surface.ChunkScrolls);

        File.WriteAllText(path, WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Surface.WindowedBegins.Count);
        Assert.True(harness.ViewModel.IsWindowed);
    });

    [Fact]
    public Task ALoadThatSupersedesAWindowedOne_ReleasesItsDocument_AndItsOutline() => wpf.RunAsync(async () =>
    {
        var opened = new LifetimeTracker();
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero), new TrackingWindowedRenderer(WindowedViewModelDocument.CreateRenderer(), opened));
        var big = harness.WriteDocument("big.md", WindowedViewModelDocument.SectionCount);
        var small = harness.WriteDocument("small.md", WindowedViewModelDocument.SmallSectionCount);
        var pageReady = new TaskCompletionSource();
        harness.Surface.HoldNextWindowedBegin = pageReady;
        var firstLoad = harness.ViewModel.OpenPathAsync(big);
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 1);

        await harness.ViewModel.OpenPathAsync(small);
        await firstLoad;

        Assert.Equal(1, opened.Count);
        Assert.False(harness.ViewModel.IsIndexing);
        Assert.False(harness.ViewModel.IsWindowed);
        Assert.Equal(2 * WindowedViewModelDocument.SmallSectionCount, harness.ViewModel.Outline.Count);
        Assert.Null(harness.ViewModel.ErrorMessage);
        pageReady.TrySetResult();
        await opened.AssertCollectedAsync();
    });

    [Fact]
    public Task ClosingTheTab_StopsThePass_AndReleasesTheDocument_AndNothingFiresAfterIt() => wpf.RunAsync(async () =>
    {
        var opened = new LifetimeTracker();
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero), new TrackingWindowedRenderer(WindowedViewModelDocument.CreateRenderer(), opened));
        var path = harness.WriteDocument("big.md", WindowedViewModelDocument.SectionCount);
        await harness.ViewModel.OpenPathAsync(path);
        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);
        var surface = harness.Surface;
        var shown = surface.ShownChunks.Count;

        harness.ViewModel.Dispose();

        Assert.False(surface.HasSubscribers);
        Assert.False(harness.ViewModel.IsIndexing);
        surface.RaiseChunksRequested(new ChunkRequest(surface.CurrentGeneration, [1, 2]));
        surface.RaiseAnchorMissing(new AnchorRequest(surface.CurrentGeneration, AnchorNotes));
        await Task.Delay(Settle);
        Assert.Equal(shown, surface.ShownChunks.Count);
        Assert.Empty(surface.ChunkScrolls);

        Assert.Equal(2, opened.Count);
        await opened.AssertCollectedAsync();
    });

    [Fact]
    public Task AClosedWindowedTab_LeavesNeitherItsViewModelNorItsDocumentsReachable() => wpf.RunAsync(async () =>
    {
        var tracker = await UseAndCloseAWindowedTabAsync();

        Assert.Equal(4, tracker.Count);
        await tracker.AssertCollectedAsync();
    });

    /// <summary>Kept out of the test body, so no local of the test still holds what was closed.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<LifetimeTracker> UseAndCloseAWindowedTabAsync()
    {
        var tracker = new LifetimeTracker();
        using var harness = new WindowedViewModelHarness(WindowedViewModelDocument.Policy(TimeSpan.Zero), new TrackingWindowedRenderer(WindowedViewModelDocument.CreateRenderer(), tracker));
        tracker.Track(harness.ViewModel);
        tracker.Track(harness.Surface);
        var path = await harness.OpenAndIndexAsync(WindowedViewModelDocument.Build(WindowedViewModelDocument.SectionCount));
        await WaitUntilAsync(() => harness.ViewModel.Outline.Count > 0);
        harness.ViewModel.IsFindOpen = true;
        harness.ViewModel.FindText = WindowedViewModelDocument.Term;
        await WaitUntilAsync(() => harness.Surface.FindHighlights.Count == 1);
        harness.Surface.RaiseChunksRequested(new ChunkRequest(harness.Surface.CurrentGeneration, [1, 2, 3]));
        harness.Surface.RaiseAnchorMissing(new AnchorRequest(harness.Surface.CurrentGeneration, AnchorNotes));
        await WaitUntilAsync(() => harness.Surface.ShownChunks.Count == 4 && harness.Surface.ChunkScrolls.Count == 1);
        harness.ViewModel.SelectedHeading = harness.ViewModel.Outline[^1];
        await harness.ViewModel.ReloadCommand.ExecuteAsync(null);
        File.Delete(path);
        harness.ViewModel.Dispose();
        return tracker;
    }

    [Fact]
    public void TheDefaultPolicy_UsesTheSharedLimits_AndIsRegisteredForTheViewModels()
    {
        using var provider = AppComposition.CreateServices().BuildServiceProvider();
        var policy = provider.GetRequiredService<MainWindowedLoadPolicy>();

        Assert.Equal(WindowedDocumentLimits.ThresholdChars, policy.ThresholdChars);
        Assert.Equal(WindowedDocumentLimits.LiveBudgetChars, policy.LiveBudgetChars);
        Assert.Equal(MainWindowedLoadPolicy.DefaultFindDebounce, policy.FindDebounce);
        Assert.Equal(TimeSpan.FromMilliseconds(250), policy.FindDebounce);
    }

    private static void RecordIndexState(MainViewModel viewModel, PropertyChangedEventArgs e, List<string> changes, List<string> texts, List<double> progress)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsIndexing):
                changes.Add($"IsIndexing:{viewModel.IsIndexing}");
                break;
            case nameof(MainViewModel.IsLoading):
                changes.Add($"IsLoading:{viewModel.IsLoading}");
                break;
            case nameof(MainViewModel.IndexProgress):
                progress.Add(viewModel.IndexProgress);
                break;
            case nameof(MainViewModel.IndexStatusText) when viewModel.IsIndexing:
                texts.Add(viewModel.IndexStatusText);
                break;
        }
    }
}
