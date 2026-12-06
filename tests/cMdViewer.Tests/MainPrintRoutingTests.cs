using System.IO;
using System.Text;
using cMdViewer.Core.Rendering;

namespace cMdViewer.Tests;

/// <summary>The print command prints through the surface for a normal document and through the print window for a windowed one.</summary>
public sealed class MainPrintRoutingTests
{
    private const string SmallFileName = "small.md";
    private const string HugeFileName = "huge.md";
    private const string SmallMarkdown = "# Small\n\nA short document.\n";
    private const int HugeParagraphChars = 4000;

    [Fact]
    public async Task Print_OfANormalDocument_PrintsThroughTheSurface()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile(SmallFileName, SmallMarkdown);
        await harness.ViewModel.OpenPathAsync(path);

        harness.ViewModel.PrintCommand.Execute(null);
        harness.Ui.Drain();

        Assert.Equal(1, harness.Surface.PrintCount);

        // The tab keeps the surface's own short wait for the page.
        Assert.Empty(harness.Surface.PrintTimeouts);
        Assert.Empty(harness.Windows.ShownPrintPaths);
    }

    [Fact]
    public async Task Print_OfAWindowedDocument_OpensThePrintWindowInsteadOfPrintingThePartThePageHolds()
    {
        using var harness = new MainViewModelHarness();
        var path = WriteWindowedFile(harness);
        await harness.ViewModel.OpenPathAsync(path);

        var printing = harness.ViewModel.PrintCommand.ExecuteAsync(null);

        // The modal window starts its own message loop, which must not begin inside the callback that raised the command.
        Assert.Empty(harness.Windows.ShownPrintPaths);
        harness.Ui.Drain();
        await printing;

        Assert.Equal([path], harness.Windows.ShownPrintPaths);
        Assert.Equal(0, harness.Surface.PrintCount);
    }

    [Fact]
    public async Task Print_OfAWindowedDocument_NeverStacksASecondPrintWindowBehindTheFirst()
    {
        using var harness = new MainViewModelHarness();
        var path = WriteWindowedFile(harness);
        await harness.ViewModel.OpenPathAsync(path);

        var first = harness.ViewModel.PrintCommand.ExecuteAsync(null);
        var second = harness.ViewModel.PrintCommand.ExecuteAsync(null);
        harness.Ui.Drain();
        await Task.WhenAll(first, second);

        Assert.Equal([path], harness.Windows.ShownPrintPaths);
    }

    [Fact]
    public void Print_WithoutADocument_CannotRun()
    {
        using var harness = new MainViewModelHarness();

        Assert.False(harness.ViewModel.PrintCommand.CanExecute(null));
    }

    /// <summary>A file just past the windowed threshold, in plain paragraphs so it renders quickly.</summary>
    private static string WriteWindowedFile(MainViewModelHarness harness)
    {
        var path = Path.Combine(harness.Folder, HugeFileName);
        var paragraph = new string('a', HugeParagraphChars);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        long written = 0;
        for (var part = 0; written <= WindowedDocumentLimits.ThresholdChars; part++)
        {
            var text = $"## Part {part}\n\n{paragraph}\n\n";
            writer.Write(text);
            written += text.Length;
        }

        return path;
    }
}
