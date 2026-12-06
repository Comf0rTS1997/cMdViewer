using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using cMdViewer.Core.Documents;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Streams real documents through the real reading surface in a live WebView2 whose host window is never shown.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceIntegrationTests : IDisposable
{
    private const string DocumentFileName = "features.md";
    private const string LinkedFileName = "other.md";
    private const string ImageFolderName = "images";
    private const string ImageFileName = "pixel.png";
    private const string BigFileName = "big.md";
    private const string SmallFileName = "small.md";
    private const int ImageSize = 4;
    private const int BytesPerPixel = 4;
    private const double ImageDpi = 96;
    private const byte OpaqueChannel = 0xFF;
    private const string FindTerm = "zebra";
    private const int FindTermOccurrences = 3;
    private const int FirstMatchIndex = 1;
    private const int SecondMatchIndex = 2;
    private const double TestZoomFactor = 1.5;
    private const double DefaultZoomFactor = 1.0;
    private const double PixelRatioTolerance = 0.01;
    private const int BigDocumentParagraphs = 24000;
    private const string BigDocumentMarker = "first-document-paragraph";
    private const string SmallDocumentTitle = "Second document";
    private const string DarkTheme = "dark";
    private const string LightTheme = "light";
    private const string InPageLink = "#data-table";
    private const string DocumentLink = "other.md#part";
    private const string WebLink = "https://example.com/";
    private const string ScrolledHeadingId = "sample-code";
    private const int MathElements = 2;
    private const string ExpectedHeadingText = "Integration document";

    // Mirrors MarkdownSurface's in-flight window, so the first load is waiting for acknowledgements when it is superseded.
    private const int PendingSectionWindow = 32;
    private const int FreezeMilliseconds = 3000;

    private const string FeatureMarkdown = """
        # Integration document

        Inline math $E = mc^2$ sits next to a [linked page](other.md#part), an [in-page jump](#data-table) and a [web link](https://example.com/).

        ## Sample code

        ```csharp
        public sealed class Greeter
        {
            public string Greet(string name) => $"Hello, {name}!";
        }
        ```

        ## Data table

        | Left | Centered | Right |
        |:-----|:--------:|------:|
        | one  | two      | three |

        ## Flow

        ```mermaid
        graph TD
            A[Start] --> B{Choice}
            B -->|Yes| C[Done]
        ```

        ## Graph

        ```dot
        digraph G { first -> second; second -> third; }
        ```

        ## Formula

        $$
        \int_0^1 x^2 \, dx = \frac{1}{3}
        $$

        > [!NOTE]
        > Alerts render as callouts.

        ## Picture

        ![pixel](images/pixel.png)

        A zebra here, a zebra there, and one more zebra at the end.
        """;

    private const string LinkedMarkdown = "# Other\n\n## Part\n\nLinked page.\n";

    private const string DetailsFileName = "details.md";
    private const int DetailsParagraphs = 500;
    private const string SectionedFileName = "sectioned.md";
    private const string LazyFileName = "lazy.md";
    private const string FarCodeFileName = "far-code.md";
    private const int FarCodeBlocks = 2;

    // The page inserts what arrived in at most a few batches a second, so a quick load needs far fewer insertions than it has sections.
    private const int MinSectionsPerInsertion = 3;
    private const string LayoutFileName = "layout.md";
    private const int SectionedParts = 30;
    private const int TopicsPerPart = 50;
    private const int TopicLengthCycle = 4;
    private const int ParkOffset = 50;
    private const double AnchorTolerance = 3;
    private const int LazyFillerParagraphs = 400;
    private const int LazyDiagrams = 3;
    private const int LazyMath = 2;
    private const int WideTableColumns = 14;
    private const int LongCodeLineRepeats = 30;
    private const string CopiedLabel = "Copied";
    private const string ScrollOverflow = "auto";
    private const string InsetFileName = "inset.md";
    private const double FindBoxInset = 48;
    private const double LargeInset = 200;
    private const int InsetFillerParagraphs = 120;
    private const int HiddenMatchParagraph = 60;
    private const string HiddenMatchTerm = "quagga";
    private const int CoveredGap = 20;
    private const double InsetTolerance = 1;
    private const string ReadyMessageType = "ready";
    private const string EmulateMediaMethod = "Emulation.setEmulatedMedia";
    private const string PrintMedia = "print";
    private const string ScreenMedia = "";

    // Node fills Mermaid bakes into a flowchart's style for its default and dark themes.
    private const string MermaidLightNodeFill = "fill:#ECECFF";
    private const string MermaidDarkNodeFill = "fill:#1f2020";

    private static readonly string[] AnchorTargets = ["part-4-topic-17", "part-11-topic-33", "part-19-topic-2", "part-26-topic-45", "part-8-topic-0"];
    private static readonly string[] ColorParts = ["page", "text", "code", "tableHeader", "link", "keyword"];

    private static readonly string[] ExpectedHeadingIds =["integration-document", "sample-code", "data-table", "flow", "graph", "formula", "picture"];
    private static readonly string[] ExpectedHeaderAlignments = ["left", "center", "right"];

    // Two steps in from one wheel notch of -100, nothing without Ctrl, then one step out from +50.
    private static readonly int[] ExpectedZoomSteps = [1, 1, -1];

    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);
    private static readonly SurfaceAppearance DarkAppearance = new(true, "Segoe UI", "Consolas", 18, Colors.LightSkyBlue, Color.FromRgb(0x20, 0x20, 0x20));

    // Each entry is a keydown init and the shortcut name the page must report, or null when it must report nothing.
    private static readonly (string Init, string? Name)[] KeyPresses =
    [
        ("{ key: 'o', ctrlKey: true }", "open"),
        ("{ key: 'f', ctrlKey: true }", "find"),
        ("{ key: 'p', ctrlKey: true }", "print"),
        ("{ key: 'b', ctrlKey: true }", "toggleOutline"),
        ("{ key: ',', ctrlKey: true }", "settings"),
        ("{ key: 'a' }", null),
        ("{ key: '=', ctrlKey: true }", "zoomIn"),
        ("{ key: '-', ctrlKey: true }", "zoomOut"),
        ("{ key: '0', ctrlKey: true }", "zoomReset"),
        ("{ key: 'F5' }", "reload"),
        ("{ key: 'ArrowLeft', altKey: true }", "back"),
        ("{ key: 'ArrowRight', altKey: true }", "forward"),
        ("{ key: 'Escape' }", "escape"),
    ];

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerSurface").FullName;
    private readonly string documentPath;

    public MarkdownSurfaceIntegrationTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
        documentPath = Path.Combine(folder, DocumentFileName);
        File.WriteAllText(documentPath, FeatureMarkdown);
        File.WriteAllText(Path.Combine(folder, LinkedFileName), LinkedMarkdown);
        WritePixelImage(Path.Combine(folder, ImageFolderName, ImageFileName));
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task Document_RendersEveryFeatureInTheLivePage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);

        var shown = await host.ShowAsync(documentPath);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.EnhancementsDone, "code, diagrams and math to render");
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.ImageLoaded, "the relative image to load");
        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts);

        Assert.Equal(1, page.GetProperty("codeBlocks").GetInt32());
        Assert.Equal(1, page.GetProperty("highlighted").GetInt32());
        Assert.True(page.GetProperty("highlightTokens").GetInt32() > 0, "highlight.js produced no tokens.");
        Assert.Equal(1, page.GetProperty("tables").GetInt32());
        Assert.Equal(ExpectedHeaderAlignments, Strings(page, "headerAlignments"));
        Assert.Equal(1, page.GetProperty("mermaid").GetInt32());
        Assert.Equal(1, page.GetProperty("graphviz").GetInt32());
        Assert.Equal(0, page.GetProperty("diagramErrors").GetInt32());
        Assert.True(page.GetProperty("katex").GetInt32() >= MathElements, "Inline and display math did not both render.");
        Assert.Equal(1, page.GetProperty("displayMath").GetInt32());
        Assert.Equal(1, page.GetProperty("alerts").GetInt32());
        Assert.Equal(ExpectedHeadingIds, Strings(page, "headingIds"));
        Assert.Equal(ExpectedHeadingIds, shown.SelectMany(section => section.Headings).Select(heading => heading.Id));

        var baseUrl = DocumentVirtualHost.For(documentPath).BaseUrl;
        Assert.Equal(baseUrl, page.GetProperty("baseHref").GetString());
        Assert.Equal($"{baseUrl}{ImageFolderName}/{ImageFileName}", page.GetProperty("imageSource").GetString());
        Assert.Equal(ImageSize, page.GetProperty("imageWidth").GetInt32());
        AssertPageIsClean(host, page);
    });

    [Fact]
    public Task Appearance_AndZoom_ReachThePage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(documentPath);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.EnhancementsDone, "code, diagrams and math to render");

        var lightDiagramId = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.MermaidSvgId)).GetString();

        host.Surface.ApplyAppearance(DarkAppearance);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.ThemeIs(DarkTheme), "the dark theme");
        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceTestScripts.MermaidSvgId)).GetString() != lightDiagramId,
            "the Mermaid diagram to be redrawn for the dark theme");
        Assert.Equal(DarkAppearance.FontSize, (await host.EvaluateAsync(MarkdownSurfaceTestScripts.FontSize)).GetDouble());

        host.Surface.ApplyAppearance(LightAppearance);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.ThemeIs(LightTheme), "the light theme");

        var basePixelRatio = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.PixelRatio)).GetDouble();
        host.Surface.ZoomFactor = TestZoomFactor;
        Assert.Equal(TestZoomFactor, host.WebView.ZoomFactor);
        await host.WaitUntilAsync(
            async () => Math.Abs((await host.EvaluateAsync(MarkdownSurfaceTestScripts.PixelRatio)).GetDouble() - (basePixelRatio * TestZoomFactor)) < PixelRatioTolerance,
            "the page zoom to follow ZoomFactor");
        host.Surface.ZoomFactor = DefaultZoomFactor;

        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task PageInput_ArrivesAsSurfaceEvents() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(documentPath);

        await host.EvaluateAsync(MarkdownSurfaceTestScripts.Wheel(true, MarkdownSurfaceTestScripts.TwoStepsIn));
        await host.EvaluateAsync(MarkdownSurfaceTestScripts.Wheel(false, MarkdownSurfaceTestScripts.OneStepOut));
        await host.EvaluateAsync(MarkdownSurfaceTestScripts.Wheel(true, MarkdownSurfaceTestScripts.OneStepOut));
        await host.WaitUntilAsync(() => host.ZoomSteps.Count >= ExpectedZoomSteps.Length, "every Ctrl+wheel step");
        Assert.Equal(ExpectedZoomSteps, host.ZoomSteps);

        var dispatched = await host.EvaluateAsync(MarkdownSurfaceTestScripts.KeyDowns(KeyPresses.Select(press => press.Init)));
        var expectedNames = KeyPresses.Where(press => press.Name is not null).Select(press => press.Name!).ToArray();
        await host.WaitUntilAsync(() => host.Shortcuts.Count >= expectedNames.Length, "every shortcut");
        Assert.Equal(expectedNames, host.Shortcuts);

        // dispatchEvent returns false exactly when the page called preventDefault, which it must do for shortcuts only.
        Assert.Equal(KeyPresses.Select(press => press.Name is null), dispatched.EnumerateArray().Select(result => result.GetBoolean()));

        Assert.True((await host.EvaluateAsync(MarkdownSurfaceTestScripts.Click(InPageLink))).GetBoolean());
        Assert.True((await host.EvaluateAsync(MarkdownSurfaceTestScripts.Click(DocumentLink))).GetBoolean());
        Assert.True((await host.EvaluateAsync(MarkdownSurfaceTestScripts.Click(WebLink))).GetBoolean());
        string[] expectedLinks = [DocumentLink, WebLink];
        await host.WaitUntilAsync(() => host.Links.Count >= expectedLinks.Length, "the link activations");
        Assert.Equal(expectedLinks, host.Links);

        host.Surface.ScrollToHeading(ScrolledHeadingId);
        await host.WaitUntilAsync(() => host.ActiveHeadings.LastOrDefault() == ScrolledHeadingId, "scroll spy to report the heading");

        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task SecondDocument_SupersedesAFirstStillStreaming() => wpf.RunAsync(async () =>
    {
        var bigPath = WriteBigDocument();
        var smallPath = Path.Combine(folder, SmallFileName);
        File.WriteAllText(smallPath, $"# {SmallDocumentTitle}\n\nShort.\n");
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var firstShown = 0;

        // A frozen page acknowledges nothing, so the first load fills its window of sections and then waits.
        var freeze = host.EvaluateAsync(MarkdownSurfaceTestScripts.Freeze(FreezeMilliseconds));
        await host.WaitUntilAsync(() => host.PageMessageTypes.Contains(MarkdownSurfaceTestScripts.FrozenMessageType), "the page to freeze");
        var first = host.ShowAsync(bigPath, _ => firstShown++);
        await host.WaitUntilAsync(() => firstShown >= PendingSectionWindow, "the first load to fill its window");

        // The first load is never cancelled by its caller: superseding alone must end it.
        var second = host.ShowAsync(smallPath);
        await freeze.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await second.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout));
        Assert.Equal(PendingSectionWindow, firstShown);

        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocumentSummary(BigDocumentMarker));
        Assert.Equal(SmallDocumentTitle, page.GetProperty("title").GetString());
        Assert.False(page.GetProperty("containsMarker").GetBoolean(), "Content of the superseded document is still on the page.");
        Assert.Equal(DocumentVirtualHost.For(smallPath).BaseUrl, page.GetProperty("baseHref").GetString());
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task Find_ReportsTheOneBasedActiveMatch() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(documentPath);
        var find = host.WebView.CoreWebView2.Find;

        await host.Surface.FindAsync(FindTerm);
        await host.WaitUntilAsync(() => find.MatchCount == FindTermOccurrences && find.ActiveMatchIndex > 0, "the find session to settle");
        var firstIndex = find.ActiveMatchIndex;

        host.Surface.FindNext();
        await host.WaitUntilAsync(() => find.ActiveMatchIndex != firstIndex, "the next match");
        var secondIndex = find.ActiveMatchIndex;
        await host.WaitUntilAsync(() => host.FindStates.LastOrDefault().ActiveIndex == secondIndex, "the surface to report the next match");

        // The WebView2 documentation says the index starts at 1; this pins it against the installed runtime.
        Assert.Equal(FirstMatchIndex, firstIndex);
        Assert.Equal(SecondMatchIndex, secondIndex);
        Assert.Equal(new FindState(FindTermOccurrences, SecondMatchIndex), host.FindStates[^1]);

        host.Surface.StopFind();
        Assert.Equal(default, host.FindStates[^1]);
    });

    [Fact]
    public Task Drop_IsAllowedAndHandledByThePageWhileNavigationStaysBlocked() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(documentPath);
        Assert.True(host.WebView.AllowExternalDrop, "External drops are refused, so files dropped on the page never reach it.");

        var drag = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DragSequence);

        // Prevented defaults keep the page from navigating to a dropped file; the overlay tracks the drag.
        Assert.True(drag.GetProperty("enterPrevented").GetBoolean());
        Assert.True(drag.GetProperty("shownAfterEnter").GetBoolean());
        Assert.True(drag.GetProperty("hiddenAfterLeave").GetBoolean());
        Assert.True(drag.GetProperty("overPrevented").GetBoolean());
        Assert.True(drag.GetProperty("shownWhileOver").GetBoolean());
        Assert.True(drag.GetProperty("dropPrevented").GetBoolean());
        Assert.True(drag.GetProperty("hiddenAfterDrop").GetBoolean());
        Assert.Empty(host.DroppedFiles);

        // A navigation to a local file, as the browser would start for an unhandled drop, is cancelled by the surface.
        var viewerUrl = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.LocationHref)).GetString();
        var navigationCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.WebView.CoreWebView2.NavigationStarting += (_, e) => navigationCancelled.TrySetResult(e.Cancel);
        host.WebView.CoreWebView2.Navigate(new Uri(documentPath).AbsoluteUri);
        Assert.True(await navigationCancelled.Task.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout), "The surface let a file:// navigation start.");
        Assert.Equal(viewerUrl, (await host.EvaluateAsync(MarkdownSurfaceTestScripts.LocationHref)).GetString());
        Assert.Equal(ExpectedHeadingText, (await host.EvaluateAsync(MarkdownSurfaceTestScripts.FirstHeadingText)).GetString());
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task KeepPositionReload_PutsTheHeadingOnScreenBackWhereItWas() => wpf.RunAsync(async () =>
    {
        var path = WriteSectionedDocument();
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);

        // Most targets sit in the middle of a section, where the old restore lost the spot.
        foreach (var id in AnchorTargets)
        {
            await host.EvaluateAsync(MarkdownSurfaceTestScripts.Park(id, ParkOffset));
            await host.WaitUntilAsync(MarkdownSurfaceTestScripts.Parked, $"#{id} to rest {ParkOffset}px below the top");
            var before = await host.SettledTopAsync(id);

            await host.ReloadKeepingPositionAsync(path);
            var after = await host.SettledTopAsync(id);

            Assert.True(Math.Abs(after - before) <= AnchorTolerance, $"#{id} was {before:0.#}px from the top before the reload and {after:0.#}px after it.");
        }

        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task PreparePrint_RendersEveryLazyBlockFirst_AndThePageAnswersPrintReady() => wpf.RunAsync(async () =>
    {
        var path = WriteLazyBlocksDocument();
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);

        var before = await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks);
        Assert.Equal(0, before.GetProperty("renderedDiagrams").GetInt32());
        Assert.Equal(0, before.GetProperty("renderedMath").GetInt32());
        Assert.Equal(0, before.GetProperty("highlightedCode").GetInt32());

        Assert.True(await host.Surface.PreparePrintAsync(), "The page did not answer printReady in time.");

        var after = await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks);
        Assert.Equal(LazyDiagrams, after.GetProperty("diagrams").GetInt32());
        Assert.Equal(LazyDiagrams, after.GetProperty("renderedDiagrams").GetInt32());
        Assert.Equal(LazyMath, after.GetProperty("math").GetInt32());
        Assert.Equal(LazyMath, after.GetProperty("renderedMath").GetInt32());
        Assert.Equal(1, after.GetProperty("code").GetInt32());
        Assert.Equal(1, after.GetProperty("highlightedCode").GetInt32());
        Assert.Contains(MarkdownSurfaceTestScripts.PrintReadyMessageType, host.PageMessageTypes);
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task LargeDocument_GoesIntoThePageInFewBatches_AndEndsComplete() => wpf.RunAsync(async () =>
    {
        var path = WriteBigDocument();
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.EvaluateAsync(MarkdownSurfaceTestScripts.CountInsertions);

        var shown = await host.ShowAsync(path);

        var facts = await host.EvaluateAsync(MarkdownSurfaceTestScripts.InsertionFacts);
        Assert.True(shown.Count > PendingSectionWindow, $"Only {shown.Count} sections were shown.");
        Assert.Equal(shown.Count, facts.GetProperty("chunks").GetInt32());
        Assert.InRange(facts.GetProperty("insertions").GetInt32(), 1, shown.Count / MinSectionsPerInsertion);
        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocumentSummary(BigDocumentMarker));
        Assert.True(page.GetProperty("containsMarker").GetBoolean(), "The streamed text is missing from the page.");
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task CodeFarBelowTheFirstScreen_IsHighlightedOnlyOnceScrolledNear() => wpf.RunAsync(async () =>
    {
        var path = WriteFarCodeDocument();
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);

        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks)).GetProperty("highlightedCode").GetInt32() == 1,
            "the code on the first screen to highlight");
        var before = await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks);
        Assert.Equal(FarCodeBlocks, before.GetProperty("code").GetInt32());
        Assert.Equal(1, before.GetProperty("highlightedCode").GetInt32());

        await host.EvaluateAsync(MarkdownSurfaceTestScripts.ScrollToEnd);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.AtEnd, "the page to rest at its bottom");
        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceTestScripts.LazyBlocks)).GetProperty("highlightedCode").GetInt32() == FarCodeBlocks,
            "the code near the end to highlight once it is scrolled to");
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task CopyButton_CopiesTheCode_AndConfirmsOnTheButton() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(WriteLayoutDocument());

        Assert.True((await host.EvaluateAsync(MarkdownSurfaceTestScripts.ClickFirstCopyButton)).GetBoolean(), "No copy button on the page.");
        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceTestScripts.CopyResult)).GetProperty("label").GetString() == CopiedLabel,
            "the copy button to confirm");

        var result = await host.EvaluateAsync(MarkdownSurfaceTestScripts.CopyResult);
        string[] expected = [result.GetProperty("code").GetString() ?? string.Empty];
        Assert.Equal(expected, Strings(result, "copied"));
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task WideTablesAndLongCodeLines_ScrollInsideTheirBoxes() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(WriteLayoutDocument());

        var overflow = await host.EvaluateAsync(MarkdownSurfaceTestScripts.Overflow);

        Assert.Equal(ScrollOverflow, overflow.GetProperty("tableOverflowX").GetString());
        Assert.True(overflow.GetProperty("tableScrolls").GetBoolean(), "The wide table does not scroll inside its wrapper.");
        Assert.True(overflow.GetProperty("tableFitsWidth").GetBoolean(), "The table wrapper is wider than the page column.");
        Assert.Equal(ScrollOverflow, overflow.GetProperty("preOverflowX").GetString());
        Assert.True(overflow.GetProperty("preScrolls").GetBoolean(), "The long code line does not scroll inside its block.");
        Assert.True(overflow.GetProperty("preFitsWidth").GetBoolean(), "The code block is wider than the page column.");
    });

    [Fact]
    public Task DarkTheme_ChangesTheColors_ButPrintsWithTheLightPalette() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(WriteLayoutDocument());
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.CodeHighlighted, "the code to be highlighted");
        var lightScreen = await host.EvaluateAsync(MarkdownSurfaceTestScripts.Colors);
        await EmulateMediaAsync(host, PrintMedia);
        var lightPrint = await host.EvaluateAsync(MarkdownSurfaceTestScripts.Colors);
        await EmulateMediaAsync(host, ScreenMedia);

        host.Surface.ApplyAppearance(DarkAppearance);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.ThemeIs(DarkTheme), "the dark theme");
        var darkScreen = await host.EvaluateAsync(MarkdownSurfaceTestScripts.Colors);
        await EmulateMediaAsync(host, PrintMedia);
        var darkPrint = await host.EvaluateAsync(MarkdownSurfaceTestScripts.Colors);
        await EmulateMediaAsync(host, ScreenMedia);

        foreach (var part in ColorParts)
        {
            Assert.NotEqual(lightScreen.GetProperty(part).GetString(), darkScreen.GetProperty(part).GetString());
            Assert.Equal(lightPrint.GetProperty(part).GetString(), darkPrint.GetProperty(part).GetString());
        }

        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task ThemeSwitch_DuringAMermaidRender_EndsInTheNewTheme() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(WriteLazyBlocksDocument());

        await host.EvaluateAsync(MarkdownSurfaceTestScripts.SwitchThemeDuringSecondMermaidRender);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.RaceFinished, "the raced render to finish");

        // The raced render itself still used the light theme; only a redraw can fix it.
        Assert.True((await host.EvaluateAsync(MarkdownSurfaceTestScripts.RacedStyleContains(MermaidLightNodeFill))).GetBoolean(), "The render did not race the theme switch.");
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.SecondMermaidStyleContains(MermaidDarkNodeFill), "the raced diagram to be redrawn dark");
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task LongDetailsBlock_StaysOneElement_HoldingAllItsContent() => wpf.RunAsync(async () =>
    {
        var builder = new StringBuilder("# Details\n\n<details><summary>More</summary>\n\n");
        for (var index = 0; index < DetailsParagraphs; index++)
        {
            builder.Append("## Inside ").Append(index).Append("\n\nParagraph ").Append(index).Append(" inside the collapsible block, lorem ipsum dolor sit amet, consectetur adipiscing elit.\n\n");
        }

        builder.Append("</details>\n\n## After details\n\nOutside.\n");
        var path = Path.Combine(folder, DetailsFileName);
        File.WriteAllText(path, builder.ToString());
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);

        var shown = await host.ShowAsync(path);
        var page = await host.EvaluateAsync(MarkdownSurfaceTestScripts.DetailsFacts);

        Assert.True(shown.Count > 1, "The document was too short to be streamed in several sections.");
        Assert.Equal(1, page.GetProperty("details").GetInt32());
        Assert.Equal(DetailsParagraphs, page.GetProperty("paragraphsInside").GetInt32());
        Assert.True(page.GetProperty("afterIsOutside").GetBoolean(), "The heading after </details> ended up inside it.");
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task BottomInset_PadsTheEndOfThePageInPagePixels_AndReachesAFreshPage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(WriteInsetDocument());
        var basePadding = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocPaddingBottom)).GetDouble();

        host.Surface.BottomInset = FindBoxInset;
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding + FindBoxInset), "the inset to pad the end of the page");

        // Scrolled to the end, the last line keeps the page's usual bottom margin above the covered strip.
        await host.EvaluateAsync(MarkdownSurfaceTestScripts.ParkAtEnd);
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.Parked, "the page to rest at its end");
        var gap = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.LastBlockGap)).GetDouble();
        Assert.True(gap >= basePadding + FindBoxInset - InsetTolerance, $"The last block ends {gap:0.#}px above the bottom of the page.");

        // Zoom makes CSS pixels larger, so the same covered strip takes fewer of them.
        host.Surface.ZoomFactor = TestZoomFactor;
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.BottomInsetIs(FindBoxInset / TestZoomFactor), "the inset to follow the zoom");
        host.Surface.ZoomFactor = DefaultZoomFactor;
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding + FindBoxInset), "the inset to follow the zoom back");

        // A restarted page starts without any inset, so the surface sends it again once the page is ready.
        var viewerUrl = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.LocationHref)).GetString();
        var readyCount = host.PageMessageTypes.Count(type => type == ReadyMessageType);
        host.WebView.CoreWebView2.Navigate(viewerUrl);
        await host.WaitUntilAsync(() => host.PageMessageTypes.Count(type => type == ReadyMessageType) > readyCount, "the fresh page to report ready");
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding + FindBoxInset), "the fresh page to get the inset");

        host.Surface.BottomInset = 0;
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding), "the end of the page to shrink back");
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    [Fact]
    public Task Find_MovesAMatchOutFromUnderTheInset() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(WriteInsetDocument());
        var basePadding = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.DocPaddingBottom)).GetDouble();
        host.Surface.BottomInset = LargeInset;
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.DocPaddingIs(basePadding + LargeInset), "the inset");

        // The match starts on screen but under the find box, where a plain find would leave it.
        await host.EvaluateAsync(MarkdownSurfaceTestScripts.ParkAboveBottom(HiddenMatchTerm, CoveredGap));
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.Parked, "the match to rest under the inset");
        var find = host.WebView.CoreWebView2.Find;

        await host.Surface.FindAsync(HiddenMatchTerm);
        await host.WaitUntilAsync(() => find.MatchCount == 1 && find.ActiveMatchIndex == 1, "the find session to settle");
        await host.WaitUntilAsync(
            async () => (await host.EvaluateAsync(MarkdownSurfaceTestScripts.GapBelow(HiddenMatchTerm))).GetDouble() >= LargeInset - InsetTolerance,
            "the match to be scrolled above the inset");
        host.Surface.StopFind();
        AssertPageIsClean(host, await host.EvaluateAsync(MarkdownSurfaceTestScripts.PageFacts));
    });

    private string WriteInsetDocument()
    {
        var builder = new StringBuilder("# Inset\n\n");
        for (var index = 0; index < InsetFillerParagraphs; index++)
        {
            var text = index == HiddenMatchParagraph ? $"A lone {HiddenMatchTerm} grazes here." : "Filler paragraph that pushes the end of the page further down.";
            builder.Append(text).Append(' ').Append(index).Append("\n\n");
        }

        builder.Append("The last line of the document.\n");
        var path = Path.Combine(folder, InsetFileName);
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    private static Task EmulateMediaAsync(MarkdownSurfaceTestHost host, string media) =>
        host.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(EmulateMediaMethod, JsonSerializer.Serialize(new { media }));

    private string WriteSectionedDocument()
    {
        var builder = new StringBuilder("# Sectioned document\n\n");
        AppendParts(builder);
        var path = Path.Combine(folder, SectionedFileName);
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    private static void AppendParts(StringBuilder builder)
    {
        for (var part = 0; part < SectionedParts; part++)
        {
            builder.Append("## Part ").Append(part).Append("\n\n");
            for (var topic = 0; topic < TopicsPerPart; topic++)
            {
                builder.Append("### Part ").Append(part).Append(" topic ").Append(topic).Append("\n\n");
                builder.Append(string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet, consectetur adipiscing elit. ", (topic % TopicLengthCycle) + 1))).Append("\n\n");
            }
        }
    }

    /// <summary>Diagrams, math and code far below the first screen, so none of them renders until something asks for it.</summary>
    private string WriteLazyBlocksDocument()
    {
        var builder = new StringBuilder("# Print test\n\n");
        for (var index = 0; index < LazyFillerParagraphs; index++)
        {
            builder.Append("Filler paragraph ").Append(index).Append(" keeps the blocks below far away from the first screen.\n\n");
        }

        builder.Append("```mermaid\ngraph TD\n    A[Start] --> B[Done]\n```\n\n");
        builder.Append("```dot\ndigraph G { first -> second; }\n```\n\n");
        builder.Append("Inline math $a^2 + b^2 = c^2$ and a block:\n\n$$\n\\int_0^1 x \\, dx\n$$\n\n");
        builder.Append("```csharp\npublic sealed class Printed { }\n```\n\n");
        builder.Append("```mermaid\ngraph LR\n    C[Second] --> D[Diagram]\n```\n");
        var path = Path.Combine(folder, LazyFileName);
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    private string WriteLayoutDocument()
    {
        var header = string.Join(" | ", Enumerable.Range(0, WideTableColumns).Select(column => $"Column {column} heading"));
        var divider = string.Join(" | ", Enumerable.Repeat("---", WideTableColumns));
        var row = string.Join(" | ", Enumerable.Range(0, WideTableColumns).Select(column => $"value-{column}-without-spaces-to-break"));
        var longLine = string.Concat(Enumerable.Repeat("veryLongIdentifier", LongCodeLineRepeats));
        var markdown = $"# Layout\n\nA [link](https://example.com/) first.\n\n```csharp\npublic static class Wide {{ public const string Value = \"{longLine}\"; }}\n```\n\n| {header} |\n| {divider} |\n| {row} |\n";
        var path = Path.Combine(folder, LayoutFileName);
        File.WriteAllText(path, markdown);
        return path;
    }

    private static void AssertPageIsClean(MarkdownSurfaceTestHost host, JsonElement page)
    {
        Assert.True(page.GetProperty("probeInstalled").GetBoolean(), "The CSP and error probe was not injected before the page loaded.");
        Assert.Empty(Strings(page, "cspViolations"));
        Assert.Empty(Strings(page, "pageErrors"));
        Assert.Empty(host.ConsoleProblems);
        Assert.Empty(host.ScriptFailures);
        Assert.False(host.IsHostWindowVisible, "The host window became visible.");
    }

    private static string[] Strings(JsonElement page, string property) =>
        page.GetProperty(property).EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();

    /// <summary>One code block on the first screen and one after dozens of sections of text.</summary>
    private string WriteFarCodeDocument()
    {
        var builder = new StringBuilder("# Far code\n\n```csharp\npublic sealed class Near { }\n```\n\n");
        AppendParts(builder);
        builder.Append("```csharp\npublic sealed class Far { }\n```\n");
        var path = Path.Combine(folder, FarCodeFileName);
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    private string WriteBigDocument()
    {
        var builder = new StringBuilder();
        for (var index = 0; index < BigDocumentParagraphs; index++)
        {
            builder.Append(BigDocumentMarker).Append(' ').Append(index).Append(": the quick brown fox jumps over the lazy dog, again and again and again.\n\n");
        }

        var path = Path.Combine(folder, BigFileName);
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    private static void WritePixelImage(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stride = ImageSize * BytesPerPixel;
        var pixels = Enumerable.Repeat(OpaqueChannel, stride * ImageSize).ToArray();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(ImageSize, ImageSize, ImageDpi, ImageDpi, PixelFormats.Bgra32, null, pixels, stride)));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
