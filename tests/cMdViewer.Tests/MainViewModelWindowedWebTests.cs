using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;

namespace cMdViewer.Tests;

/// <summary>The real view model with the real page: a document above the threshold is shown a window at a time, and the outline, find and links reach the whole of it.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MainViewModelWindowedWebTests : IDisposable
{
    private const string LargeFileSuffix = " · large file, loaded on demand";
    private const string FindTerm = "quokka";
    private const string FarTarget = "far-target";
    private const string FarHeading = "section-15000";
    private const int SectionCount = 18_000;
    private const int FarTargetSection = 9_000;
    private const int LinkSection = 2;
    private const int ThresholdChars = 2 * 1024 * 1024;
    private const int LiveBudgetChars = 1024 * 1024;
    private const double AlignedAtMost = 120;
    private const double AlignedAtLeast = -2;

    // The term sits in sections of chunks far apart, and the first of them is on the first screen's chunk.
    private static readonly int[] TermSections = [5, 6_000, 12_000, 17_900];

    private const string FirstChunkVisible = """
        (() => {
            const heading = document.querySelector('#doc > .chunk[data-chunk="0"] h2');
            return heading !== null && heading.getBoundingClientRect().top < innerHeight;
        })()
        """;

    private const string ActiveMatchParagraph = """
        (() => {
            const range = [...(CSS.highlights.get('find-active') ?? [])][0];
            return range ? range.startContainer.parentElement.closest('p')?.textContent ?? '' : '';
        })()
        """;

    private const string Filler =
        "Plain sentences about nothing in particular, so that thousands of sections add up to megabytes of text, far more than the page may hold at once. "
        + "Every section repeats the same words on purpose, because only their number matters here: the host serves the chunks the page asks for, "
        + "and the page drops the ones the reader has left far behind, whatever the order the reader moves in.";

    private const string PageState = """
        (() => ({
            loaded: JSON.stringify([...document.querySelectorAll('#doc > .chunk[data-chunk]')].filter(chunk => chunk.childElementCount > 0).map(chunk => Number(chunk.dataset.chunk))),
            scrollY,
            innerHeight,
            firstHeadingTop: document.querySelector('#doc > .chunk[data-chunk="0"] h2')?.getBoundingClientRect().top ?? null,
            height: document.documentElement.scrollHeight,
            highlights: [CSS.highlights.get('find-all')?.size ?? 0, CSS.highlights.get('find-active')?.size ?? 0],
            active: [...(CSS.highlights.get('find-active') ?? [])].map(range => range.toString()),
        }))()
        """;

    private static readonly TimeSpan ActiveMatchTimeout = TimeSpan.FromSeconds(20);

    private const string ScrollToTop = "(() => { scrollTo(0, 0); return true; })()";
    private const string FarTargetAbsent = "document.getElementById('far-target') === null";

    private static readonly TimeSpan FindDebounce = MainWindowedLoadPolicy.DefaultFindDebounce;

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedWeb").FullName;

    public MainViewModelWindowedWebTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task ALargeDocument_ShowsItsFirstChunk_FillsTheOutline_SearchesAndJumpsAcrossTheWholeFile_AndIsReleasedWhenTheTabCloses() => wpf.RunAsync(async () =>
    {
        var (path, headingIds) = WriteDocument();
        var policy = new MainWindowedLoadPolicy(ThresholdChars, LiveBudgetChars, FindDebounce);
        await using var session = await WindowedWebSession.StartAsync(folder, policy);
        var anchorMisses = new List<AnchorRequest>();
        session.Surface.AnchorMissing += (_, request) => anchorMisses.Add(request);

        await session.ViewModel.OpenPathAsync(path).WaitAsync(WindowedWebSession.LoadTimeout);
        session.RecordPageMessages();
        await WaitForPageAsync(session, FirstChunkVisible, "the first chunk on screen");

        Assert.True(session.ViewModel.IsWindowed);
        Assert.EndsWith(LargeFileSuffix, session.ViewModel.StatusDetails);
        await AssertOutlineFillsAsync(session, headingIds);
        await AssertFindReachesEveryChunkAsync(session);
        await AssertOutlineClickLandsAtTheHeadingAsync(session);
        await AssertLinkToAnUnloadedHeadingWorksAsync(session, anchorMisses);
        Assert.Null(session.ViewModel.ErrorMessage);

        var (closed, renderer) = await CloseTabUnderTestAsync(session);

        using (renderer)
        {
            await renderer.WaitForExitAsync().WaitAsync(WindowedWebSession.LoadTimeout);
        }

        await closed.AssertCollectedAsync();
        await session.OpenedDocuments.AssertCollectedAsync();
    });

    private static async Task AssertOutlineFillsAsync(WindowedWebSession session, IReadOnlyList<string> headingIds)
    {
        await session.WaitUntilAsync(() => session.ViewModel.Outline.Count == headingIds.Count && !session.ViewModel.IsIndexing, "the whole outline", WindowedWebSession.LoadTimeout);

        Assert.Equal(headingIds, session.ViewModel.Outline.Select(item => item.Id));
        Assert.Null(session.ViewModel.ErrorMessage);
        Assert.Equal(1.0, session.ViewModel.IndexProgress);
    }

    private static async Task AssertFindReachesEveryChunkAsync(WindowedWebSession session)
    {
        var total = TermSections.Length;
        session.ViewModel.IsFindOpen = true;
        session.ViewModel.FindText = FindTerm;

        await session.WaitUntilAsync(() => session.ViewModel.FindStatus == Active(1, total), "the count over the whole document", WindowedWebSession.LoadTimeout);
        await AssertActiveMatchOnScreenAsync(session, TermSections[0]);
        Assert.True(await LoadedChunkCountAsync(session) < await ChunkCountAsync(session), "The page holds the whole document.");

        // Each next lands in a chunk the page had to load first, and the match must end up on screen.
        for (var match = 1; match < total; match++)
        {
            session.ViewModel.FindNextCommand.Execute(null);

            Assert.Equal(Active(match + 1, total), session.ViewModel.FindStatus);
            await AssertActiveMatchOnScreenAsync(session, TermSections[match]);
        }

        session.ViewModel.FindNextCommand.Execute(null);

        Assert.Equal(Active(1, total), session.ViewModel.FindStatus);
        await AssertActiveMatchOnScreenAsync(session, TermSections[0]);
        Assert.True(await LoadedChunkCountAsync(session) < await ChunkCountAsync(session));

        // The find box is closed as a reader would before closing the tab, so no popup of it outlives the tab.
        session.ViewModel.IsFindOpen = false;
    }

    private static async Task AssertActiveMatchOnScreenAsync(WindowedWebSession session, int section)
    {
        var marker = $"in section {section}.";
        try
        {
            await session.WaitUntilAsync(async () => (await session.EvaluateAsync(ActiveMatchParagraph)).GetString()!.Contains(marker, StringComparison.Ordinal), $"the active match {marker}", ActiveMatchTimeout);
            await session.WaitUntilAsync(async () => IsOnScreen(await session.EvaluateAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPlace)), "the active match on screen", ActiveMatchTimeout);
        }
        catch (Xunit.Sdk.XunitException failure)
        {
            throw await DescribeFailureAsync(session, failure);
        }
    }

    private static async Task WaitForPageAsync(WindowedWebSession session, string script, string description)
    {
        try
        {
            await session.WaitForScriptAsync(script, description, WindowedWebSession.LoadTimeout);
        }
        catch (Xunit.Sdk.XunitException failure)
        {
            throw await DescribeFailureAsync(session, failure);
        }
    }

    // The page state at the moment of a timeout tells whether the chunk, the highlight or the scroll was missing.
    private static async Task<InvalidOperationException> DescribeFailureAsync(WindowedWebSession session, Xunit.Sdk.XunitException failure)
    {
        var state = await session.EvaluateAsync(PageState);
        var seen = string.Join(" ", session.PageMessages.TakeLast(8));
        return new InvalidOperationException($"{failure.Message} Page: {state}. Status: {session.ViewModel.FindStatus}. Error: {session.ViewModel.ErrorMessage}. Messages: {seen}.", failure);
    }

    private static bool IsOnScreen(JsonElement place) =>
        place.ValueKind == JsonValueKind.Object
        && place.GetProperty("top").GetDouble() >= 0
        && place.GetProperty("bottom").GetDouble() <= place.GetProperty("available").GetDouble()
        && place.GetProperty("text").GetString() == FindTerm;

    private static async Task AssertOutlineClickLandsAtTheHeadingAsync(WindowedWebSession session)
    {
        Assert.False(await IsLoadedAsync(session, FarHeading), "The far heading is already in the page.");

        session.ViewModel.SelectedHeading = session.ViewModel.Outline.Single(item => item.Id == FarHeading);

        var top = await session.SettledTopAsync(FarHeading, WindowedWebSession.LoadTimeout);
        Assert.InRange(top!.Value, AlignedAtLeast, AlignedAtMost);
    }

    private static async Task AssertLinkToAnUnloadedHeadingWorksAsync(WindowedWebSession session, List<AnchorRequest> anchorMisses)
    {
        // The page re-aims at the heading for a few frames, which a slow frame stretches past the settled check, and it would take the scroll below back.
        await session.SettleAsync();
        await session.EvaluateAsync(ScrollToTop);
        await WaitForPageAsync(session, FirstChunkVisible, "the first chunk back on screen");
        await WaitForPageAsync(session, FarTargetAbsent, "the far chunk to be out of the page");
        await WaitForPageAsync(session, MarkdownSurfaceWindowedScripts.Click($"#{FarTarget}"), "the link on the first screen");
        await session.WaitUntilAsync(() => anchorMisses.Count > 0, "the page to report the missing anchor", WindowedWebSession.LoadTimeout);

        var top = await session.SettledTopAsync(FarTarget, WindowedWebSession.LoadTimeout);

        Assert.Equal(FarTarget, anchorMisses[0].Id);
        Assert.InRange(top!.Value, AlignedAtLeast, AlignedAtMost);
    }

    /// <summary>Kept out of the test body, so no local of the test still holds the closed tab; returns the renderer process the tab's page ran in.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(LifetimeTracker Closed, Process Renderer)> CloseTabUnderTestAsync(WindowedWebSession session)
    {
        var closed = new LifetimeTracker();
        var tab = session.Tab;
        var renderer = await session.RendererOfAsync();
        closed.Track(tab);
        closed.Track(tab.Document);
        closed.Track(tab.View);
        closed.Track(WindowedWebSession.WebViewOf(tab));
        closed.Track(session.Surface);
        Assert.Equal(1, session.OpenedDocuments.Count);

        session.Window.CloseTabCommand.Execute(tab);

        Assert.Single(session.Window.Tabs);
        return (closed, renderer);
    }

    private static string Active(int number, int total) => string.Format(CultureInfo.CurrentCulture, "{0:N0} of {1:N0}", number, total);

    private static async Task<int> LoadedChunkCountAsync(WindowedWebSession session) =>
        (await session.EvaluateAsync(MarkdownSurfaceWindowedScripts.LoadedChunks)).GetArrayLength();

    private static async Task<int> ChunkCountAsync(WindowedWebSession session) =>
        (await session.EvaluateAsync("document.querySelectorAll('#doc > .chunk[data-chunk]').length")).GetInt32();

    private static async Task<bool> IsLoadedAsync(WindowedWebSession session, string id) =>
        (await session.EvaluateAsync($"document.getElementById({JsonSerializer.Serialize(id)}) !== null")).GetBoolean();

    private (string Path, IReadOnlyList<string> HeadingIds) WriteDocument()
    {
        var builder = new StringBuilder();
        var ids = new List<string>();
        for (var section = 0; section < SectionCount; section++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"## Section {section}\n\n{Filler} Section {section}.\n\n");
            ids.Add($"section-{section}");
            if (Array.IndexOf(TermSections, section) >= 0)
            {
                builder.Append($"A {FindTerm} sits quietly here in section {section}.\n\n");
            }

            if (section == LinkSection)
            {
                builder.Append($"Follow [the far target](#{FarTarget}) to read on.\n\n");
            }

            if (section == FarTargetSection)
            {
                builder.Append("## Far target\n\nThe heading the link points at.\n\n");
                ids.Add(FarTarget);
            }
        }

        var path = Path.Combine(folder, "large.md");
        File.WriteAllText(path, builder.ToString());
        Assert.True(builder.Length > 6 * 1024 * 1024, "The document is smaller than planned.");
        return (path, ids);
    }
}
