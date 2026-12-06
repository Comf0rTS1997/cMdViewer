using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

/// <summary>The outline of a document that streams in over many sections, which reaches the sidebar in batches.</summary>
public sealed class MainViewModelOutlineTests
{
    private const string DocumentText = "# Synthetic\n";
    private const string SectionHtml = "<h2>Section</h2>";
    private const int HeadingsPerSection = 8;

    // More than one batch holds, so the outline is published in several steps.
    private const int ManySections = (OutlineBatch.MaxItems * 3 / HeadingsPerSection) + 1;

    // The view model skips progress steps smaller than a thousandth, so about a thousand notifications is the most a load can send.
    private const int ProgressSections = 3000;
    private const int MaxProgressNotifications = 1000 + 4;

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

    [Fact]
    public async Task ManyHeadings_ReachTheOutlineInDocumentOrder_AndEachOneIsSelectable()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ManySections));
        var path = harness.WriteFile("many.md", DocumentText);

        await harness.ViewModel.OpenPathAsync(path);

        var expected = ExpectedIds("a", ManySections);
        Assert.Equal(expected, harness.ViewModel.Outline.Select(item => item.Id));
        foreach (var id in new[] { expected[0], expected[expected.Count / 2], expected[^1] })
        {
            harness.Surface.RaiseActiveHeading(id);
            Assert.Equal(id, harness.ViewModel.SelectedHeading?.Id);
            Assert.Same(harness.ViewModel.Outline.Single(item => item.Id == id), harness.ViewModel.SelectedHeading);
        }

        Assert.Equal(1.0, harness.ViewModel.LoadProgress);
        Assert.False(harness.ViewModel.IsLoading);
    }

    [Fact]
    public async Task Outline_IsNotFilledOneSectionAtATime()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ManySections));
        var path = harness.WriteFile("many.md", DocumentText);
        var countsAfterSection = new List<int>();
        harness.Surface.AfterSectionShown = _ => countsAfterSection.Add(harness.ViewModel.Outline.Count);

        await harness.ViewModel.OpenPathAsync(path);

        Assert.Equal(ManySections, countsAfterSection.Count);
        Assert.Equal(0, countsAfterSection[0]);
        Assert.Equal(countsAfterSection.OrderBy(count => count), countsAfterSection);
        Assert.True(countsAfterSection.Distinct().Count() < ManySections, "Every section changed the outline.");
        Assert.Equal(ManySections * HeadingsPerSection, harness.ViewModel.Outline.Count);
    }

    [Fact]
    public async Task LoadProgress_ReachesTheEnd_WithoutAnUpdatePerSection()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ProgressSections));
        var path = harness.WriteFile("many.md", DocumentText);
        var published = new List<double>();
        harness.ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.LoadProgress))
            {
                published.Add(harness.ViewModel.LoadProgress);
            }
        };

        await harness.ViewModel.OpenPathAsync(path);

        Assert.Equal(1.0, harness.ViewModel.LoadProgress);
        Assert.Equal(1.0, published[^1]);
        Assert.Equal(published.OrderBy(value => value), published);
        Assert.True(published.Count <= MaxProgressNotifications, $"Progress was published {published.Count} times.");
        Assert.True(published.Count < ProgressSections, "Progress was published for every section.");
    }

    [Fact]
    public async Task OpeningAnotherDocumentMidLoad_ReplacesTheWholeOutline_AndLeavesNothingOfTheFirst()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ManySections), new SyntheticRenderer("b", 2));
        var first = harness.WriteFile("first.md", DocumentText);
        var second = harness.WriteFile("second.md", DocumentText);
        var gate = new TaskCompletionSource();
        harness.Surface.HoldAfterSections = new SectionHold(3, gate);

        var firstLoad = harness.ViewModel.OpenPathAsync(first);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == 3);
        harness.Surface.HoldAfterSections = null;
        await harness.ViewModel.OpenPathAsync(second);
        await firstLoad;

        var expected = ExpectedIds("b", 2);
        Assert.Equal(expected, harness.ViewModel.Outline.Select(item => item.Id));
        Assert.Equal(second, harness.ViewModel.DocumentPath);
        Assert.False(harness.ViewModel.IsLoading);
        Assert.Null(harness.ViewModel.ErrorMessage);
        harness.Surface.RaiseActiveHeading(ExpectedIds("a", ManySections)[0]);
        Assert.Null(harness.ViewModel.SelectedHeading);
        harness.Surface.RaiseActiveHeading(expected[^1]);
        Assert.Equal(expected[^1], harness.ViewModel.SelectedHeading?.Id);
        Assert.Empty(harness.Surface.ScrolledTo);
    }

    [Fact]
    public async Task ReopeningTheSameDocumentMidLoad_ShowsItsOutlineOnce()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ManySections), new SyntheticRenderer("a", ManySections));
        var path = harness.WriteFile("many.md", DocumentText);
        var gate = new TaskCompletionSource();
        harness.Surface.HoldAfterSections = new SectionHold(5, gate);

        var firstLoad = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == 5);
        harness.Surface.HoldAfterSections = null;
        await harness.ViewModel.OpenPathAsync(path);
        await firstLoad;

        Assert.Equal(ExpectedIds("a", ManySections), harness.ViewModel.Outline.Select(item => item.Id));
    }

    [Fact]
    public async Task TogglingTheOutlineMidLoad_LeavesTheCompleteOutline()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ManySections));
        var path = harness.WriteFile("many.md", DocumentText);
        var gate = new TaskCompletionSource();
        harness.Surface.HoldAfterSections = new SectionHold(ManySections / 2, gate);

        var load = harness.ViewModel.OpenPathAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == ManySections / 2);
        harness.ViewModel.ToggleOutlineCommand.Execute(null);
        Assert.False(harness.ViewModel.ShowOutline);
        harness.ViewModel.ToggleOutlineCommand.Execute(null);
        Assert.True(harness.ViewModel.ShowOutline);
        gate.SetResult();
        await load;

        Assert.Equal(ExpectedIds("a", ManySections), harness.ViewModel.Outline.Select(item => item.Id));
        Assert.True(harness.Settings.Current.ShowOutline);
    }

    [Fact]
    public async Task ASurfaceThatFailsMidLoad_KeepsTheOutlineOfTheSectionsItShowed()
    {
        using var harness = HarnessFor(new SyntheticRenderer("a", ManySections));
        var path = harness.WriteFile("many.md", DocumentText);
        harness.Surface.AfterSectionShown = shown =>
        {
            if (shown == 3)
            {
                throw new InvalidOperationException("The reading view failed.");
            }
        };

        await harness.ViewModel.OpenPathAsync(path);

        Assert.Equal(ExpectedIds("a", 3), harness.ViewModel.Outline.Select(item => item.Id));
        Assert.NotNull(harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsLoading);
    }

    private static MainViewModelHarness HarnessFor(params SyntheticRenderer[] renderers) =>
        new(new AppSettings(), new FakeUiDispatcher(), new SequenceRenderer(renderers));

    private static List<string> ExpectedIds(string prefix, int sections) =>
        Enumerable.Range(0, sections).SelectMany(section => HeadingIds(prefix, section)).ToList();

    private static IEnumerable<string> HeadingIds(string prefix, int section) =>
        Enumerable.Range(0, HeadingsPerSection).Select(heading => $"{prefix}-{section}-{heading}");

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the view model.");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>Plays one scripted renderer per open, in order, so each document's sections are known exactly.</summary>
    private sealed class SequenceRenderer(SyntheticRenderer[] renderers) : IMarkdownDocumentRenderer
    {
        private int next;

        public IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken) =>
            renderers[Math.Min(Interlocked.Increment(ref next) - 1, renderers.Length - 1)].Render(markdown, cancellationToken);

        public MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>Yields the given number of sections, each with the same number of headings whose ids carry the prefix, and progress rising evenly to one.</summary>
    private sealed class SyntheticRenderer(string prefix, int sections) : IMarkdownDocumentRenderer
    {
        public IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken)
        {
            for (var section = 0; section < sections; section++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var headings = HeadingIds(prefix, section).Select(id => new MarkdownHeading(2, id, id)).ToList();
                yield return new MarkdownSection(SectionHtml, (double)(section + 1) / sections, headings);
            }
        }

        public MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
