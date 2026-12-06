using System.IO;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

/// <summary>The print view model over a fake surface: it streams the whole document, prints once, and stops cleanly on cancel or failure.</summary>
public sealed class MainPrintViewModelTests
{
    private const string FileName = "big.md";
    private const int Parts = 60;
    private const int ParagraphChars = 2048;
    private const string LoadingText = "Loading document…";
    private const string PreparingPagesText = "Preparing pages…";
    private const string PreviewOpenText = "Print preview is open. Close this window when you are done.";
    private const string PreviewIncompleteText = "Print preview is open, but some content may be incomplete. Close this window when you are done.";
    private const string StoppedText = "Printing stopped.";
    private const string PreparingPrefix = "Preparing document… ";

    // Preparing a 20 MB document took about 4 seconds, so the largest supported files need well over the 5 seconds a tab waits.
    private static readonly TimeSpan MinimumPreparationTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task Run_StreamsTheWholeDocument_AndPrintsOnlyOnceItIsComplete()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        var printsAtEachSection = new List<int>();
        harness.Surface.AfterSectionShown = _ => printsAtEachSection.Add(harness.Surface.PrintCount);

        await harness.ViewModel.RunAsync(path);

        var show = Assert.Single(harness.Surface.Shows);
        Assert.Equal(path, show.Path);
        Assert.False(show.KeepPosition);
        Assert.True(show.Sections.Count > 1, "The document should stream as several sections.");
        Assert.Equal(ExpectedHtml(path), show.Html);
        Assert.All(printsAtEachSection, prints => Assert.Equal(0, prints));
        Assert.Equal(1, harness.Surface.PrintCount);
        Assert.False(harness.ViewModel.HasError);
    }

    [Fact]
    public async Task Run_WaitsForThePageWithALongTimeout_NotTheShortOneOfATab()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, "# Hello\n");

        await harness.ViewModel.RunAsync(path);

        var timeout = Assert.Single(harness.Surface.PrintTimeouts);
        Assert.Equal(MainPrintViewModel.PagePreparationTimeout, timeout);
        Assert.True(timeout >= MinimumPreparationTimeout, $"The print window only waits {timeout} for the page.");
    }

    [Fact]
    public async Task Run_KeepsPreparingPages_WhileThePageRendersItsBlocks_ThenOpensThePreview()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, "# Hello\n");
        var viewModel = harness.ViewModel;
        var pageAnswer = new TaskCompletionSource<bool>();
        harness.Surface.HoldNextPrint = pageAnswer;

        var run = viewModel.RunAsync(path);
        await WaitUntilAsync(() => harness.Surface.PrintTimeouts.Count == 1);

        Assert.Equal(PreparingPagesText, viewModel.StatusText);
        Assert.True(viewModel.IsWorking);
        Assert.True(viewModel.IsIndeterminate);
        Assert.Equal("Cancel", viewModel.CloseButtonText);

        pageAnswer.SetResult(true);
        await run.WaitAsync(WaitTimeout);
        Assert.Equal(PreviewOpenText, viewModel.StatusText);
        Assert.False(viewModel.IsWorking);
    }

    [Fact]
    public async Task Run_WhenThePageDoesNotConfirmInTime_StillOpensThePreviewAndSaysContentMayBeIncomplete()
    {
        using var harness = new MainPrintHarness();
        harness.Surface.IsPrintPrepared = false;
        var path = harness.WriteFile(FileName, "# Hello\n");

        await harness.ViewModel.RunAsync(path);

        Assert.Equal(1, harness.Surface.PrintCount);
        Assert.Equal(PreviewIncompleteText, harness.ViewModel.StatusText);
        Assert.False(harness.ViewModel.IsWorking);
        Assert.False(harness.ViewModel.HasError);
    }

    [Fact]
    public async Task Run_ReportsProgressUpToOne_AndTheStatusInOrder()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        var viewModel = harness.ViewModel;
        var progress = new List<double>();
        var statuses = new List<string>();
        var printsWhenPreparingPages = -1;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(viewModel.Progress))
            {
                progress.Add(viewModel.Progress);
            }

            if (e.PropertyName == nameof(viewModel.StatusText))
            {
                statuses.Add(viewModel.StatusText);
                printsWhenPreparingPages = viewModel.StatusText == PreparingPagesText ? harness.Surface.PrintCount : printsWhenPreparingPages;
            }
        };

        await viewModel.RunAsync(path);

        Assert.Equal(progress.Order(), progress);
        Assert.Equal(1.0, viewModel.Progress);
        Assert.Equal(LoadingText, statuses[0]);
        Assert.Equal(PreparingPagesText, statuses[^2]);
        Assert.Equal(PreviewOpenText, statuses[^1]);
        Assert.All(statuses[1..^2], status => Assert.StartsWith(PreparingPrefix, status, StringComparison.Ordinal));
        Assert.Contains(statuses, status => status.StartsWith(PreparingPrefix, StringComparison.Ordinal));
        Assert.Equal(0, printsWhenPreparingPages);
        Assert.False(viewModel.IsWorking);
        Assert.False(viewModel.IsIndeterminate);
        Assert.Equal("Close", viewModel.CloseButtonText);
    }

    [Fact]
    public async Task Run_ShowsAProgressBarThatIsDeterminateOnlyWhileSectionsArrive()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        var viewModel = harness.ViewModel;
        var gate = new TaskCompletionSource();
        harness.Surface.HoldAfterSections = new SectionHold(2, gate);

        var run = viewModel.RunAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == 2);

        Assert.True(viewModel.IsWorking);
        Assert.False(viewModel.IsIndeterminate);
        Assert.StartsWith(PreparingPrefix, viewModel.StatusText, StringComparison.Ordinal);
        Assert.Equal("Cancel", viewModel.CloseButtonText);

        gate.SetResult();
        await run.WaitAsync(WaitTimeout);
        Assert.Equal(PreviewOpenText, viewModel.StatusText);
    }

    [Fact]
    public async Task Run_TakesAppearanceZoomAndTitleFromTheCurrentSettings()
    {
        using var harness = new MainPrintHarness(new AppSettings { ZoomPercent = 150, FontSize = 20 });
        harness.Theme.IsDark = true;
        var path = harness.WriteFile(FileName, "# Hello\n");

        await harness.ViewModel.RunAsync(path);

        var appearance = Assert.Single(harness.Surface.Appearances);
        Assert.True(appearance.IsDark);
        Assert.Equal(20, appearance.FontSize);
        Assert.Equal(1.5, harness.Surface.ZoomFactor);
        Assert.Equal("Print - big.md - cMdViewer", harness.ViewModel.WindowTitle);
    }

    [Fact]
    public async Task Run_OfAnEmptyDocument_StillReachesOneAndPrints()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, string.Empty);

        await harness.ViewModel.RunAsync(path);

        Assert.Equal(1.0, harness.ViewModel.Progress);
        Assert.Equal(1, harness.Surface.PrintCount);
        Assert.Equal(PreviewOpenText, harness.ViewModel.StatusText);
    }

    [Fact]
    public async Task Close_WhileLoading_CancelsTheLoad_StopsTheRenderer_AndAsksTheWindowToClose()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        var viewModel = harness.ViewModel;
        var closeRequests = 0;
        viewModel.CloseRequested += (_, _) => closeRequests++;
        harness.Surface.HoldAfterSections = new SectionHold(1, new TaskCompletionSource());

        var run = viewModel.RunAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == 1);

        viewModel.CloseCommand.Execute(null);
        await run.WaitAsync(WaitTimeout);

        Assert.Equal(1, closeRequests);
        Assert.True(harness.Surface.Shows[0].Token.IsCancellationRequested);
        await Assert.Single(harness.Renderer.Renders).Ended.Task.WaitAsync(WaitTimeout);
        Assert.Equal(0, harness.Surface.PrintCount);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task Dispose_WhileLoading_CancelsTheLoad_AndLetsGoOfTheSurface()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        harness.Surface.HoldAfterSections = new SectionHold(1, new TaskCompletionSource());

        var run = harness.ViewModel.RunAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == 1);
        Assert.True(harness.Surface.HasSubscribers);

        harness.ViewModel.Dispose();
        harness.ViewModel.Dispose();
        await run.WaitAsync(WaitTimeout);

        Assert.False(harness.Surface.HasSubscribers);
        Assert.True(harness.Surface.Shows[0].Token.IsCancellationRequested);
        Assert.Equal(0, harness.Surface.PrintCount);
        Assert.False(harness.ViewModel.HasError);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => harness.ViewModel.RunAsync(path));
    }

    [Fact]
    public async Task Close_WhilePreparingPages_StopsWaitingForThePreview()
    {
        var printGate = new TaskCompletionSource<bool>();
        using var harness = new MainPrintHarness(new AppSettings(), surface => new MainPrintSurfaceSpy(surface, _ => printGate.Task));
        var path = harness.WriteFile(FileName, "# Hello\n");
        var viewModel = harness.ViewModel;

        var run = viewModel.RunAsync(path);
        await WaitUntilAsync(() => viewModel.StatusText == PreparingPagesText);

        viewModel.CloseCommand.Execute(null);
        await run.WaitAsync(WaitTimeout);

        Assert.NotEqual(PreviewOpenText, viewModel.StatusText);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task Run_WhenTheFileCannotBeRead_ShowsTheReasonAndNeverPrints()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, "# Hello\n");
        harness.Reader.Failure = new FileNotFoundException("The file is gone.");

        await harness.ViewModel.RunAsync(path);

        var viewModel = harness.ViewModel;
        Assert.True(viewModel.HasError);
        Assert.Contains(FileName, viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("The file is gone.", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsWorking);
        Assert.Equal(StoppedText, viewModel.StatusText);
        Assert.Empty(harness.Surface.Shows);
        Assert.Equal(0, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task Run_WhenTheSurfaceIsClosed_ShowsThatTheViewClosed()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, "# Hello\n");
        harness.Surface.ClosedKind = "BrowserProcessExited";

        await harness.ViewModel.RunAsync(path);

        Assert.Contains("BrowserProcessExited", harness.ViewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.False(harness.ViewModel.IsWorking);
        Assert.Equal(0, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task ProcessFailure_WhileLoading_ShowsItAndEndsTheLoad()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        harness.Surface.HoldAfterSections = new SectionHold(1, new TaskCompletionSource());

        var run = harness.ViewModel.RunAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1 && harness.Surface.Shows[0].Sections.Count == 1);
        harness.Surface.RaiseProcessFailed(new SurfaceProcessFailure("RenderProcessExited", true));
        await run.WaitAsync(WaitTimeout);

        var viewModel = harness.ViewModel;
        Assert.Contains("RenderProcessExited", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("too large", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsWorking);
        Assert.Equal(StoppedText, viewModel.StatusText);
        Assert.Equal(0, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task ReportViewFailure_KeepsItsMessage_AndEndsTheLoadThatWouldWaitForeverForTheView()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        harness.Surface.HoldNextShow = new TaskCompletionSource();

        var run = harness.ViewModel.RunAsync(path);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == 1);
        harness.ViewModel.ReportViewFailure("The view could not start.");
        await run.WaitAsync(WaitTimeout);

        Assert.Equal("The view could not start.", harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsWorking);
        Assert.Equal(0, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task ScriptFailure_IsShown_ButPrintingGoesOn()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, MainPrintDocuments.Parts(Parts, ParagraphChars));
        harness.Surface.AfterSectionShown = count =>
        {
            if (count == 1)
            {
                harness.Surface.RaiseScriptFailed("A diagram failed.");
            }
        };

        await harness.ViewModel.RunAsync(path);

        Assert.Equal("The reading view reported an error: A diagram failed.", harness.ViewModel.ErrorMessage);
        Assert.Equal(1, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task Run_Twice_Throws()
    {
        using var harness = new MainPrintHarness();
        var path = harness.WriteFile(FileName, "# Hello\n");

        await harness.ViewModel.RunAsync(path);

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.ViewModel.RunAsync(path));
    }

    private static string ExpectedHtml(string path) =>
        string.Concat(new MarkdownDocumentRenderer().Render(File.ReadAllText(path), CancellationToken.None).Select(section => section.Html));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the print view model.");
            await Task.Delay(PollInterval);
        }
    }
}
