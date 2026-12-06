using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.Tests;

/// <summary>The window service asks first and only then builds a print window, which it hands to the modal loop and releases once that returns.</summary>
[Collection(WpfCollection.Name)]
public sealed class MainPrintWindowServiceTests : IDisposable
{
    private const string FileName = "big.md";
    private const string DocumentMarkdown = "# Print me\n\nBody text.\n";

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerPrintService").FullName;

    public MainPrintWindowServiceTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task ADeclinedConfirmation_OpensNothing() => wpf.RunAsync(async () =>
    {
        using var provider = BuildProvider();
        var confirmation = new FakeMainPrintConfirmation { Answer = false };
        var shown = new List<Window>();
        var service = new WindowService(provider, confirmation, shown.Add);
        var path = WriteDocument();

        service.ShowPrintWindow(path);

        Assert.Equal([path], confirmation.Asked);
        Assert.Empty(shown);
        Assert.Empty(Application.Current.Windows);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    });

    [Fact]
    public Task AnAcceptedConfirmation_OpensAPrintWindowThatAlreadyLoadsTheDocument_AndReleasesItOnClose() => wpf.RunAsync(async () =>
    {
        using var provider = BuildProvider();
        var confirmation = new FakeMainPrintConfirmation();
        var shown = new List<MainPrintWindow>();
        var title = string.Empty;
        var wasWorking = false;
        var service = new WindowService(provider, confirmation, window =>
        {
            var print = Assert.IsType<MainPrintWindow>(window);
            var viewModel = Assert.IsType<MainPrintViewModel>(print.DataContext);
            title = viewModel.WindowTitle;
            wasWorking = viewModel.IsWorking;
            shown.Add(print);

            // Closing here stands for the user closing the dialog, which ends the modal loop.
            print.Close();
        });
        var path = WriteDocument();

        service.ShowPrintWindow(path);

        Assert.Equal([path], confirmation.Asked);
        Assert.Single(confirmation.Owners);
        Assert.Single(shown);
        Assert.Equal("Print - big.md - cMdViewer", title);
        Assert.True(wasWorking, "The load should already be under way when the dialog opens.");
        Assert.Empty(Application.Current.Windows);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    });

    [Fact]
    public void TheConfirmationText_NamesTheSize_AndLeavesItOutWhenTheFileIsGone()
    {
        const long fiftyEightMegabytes = 58L * 1024 * 1024;

        var withSize = MainPrintConfirmation.BuildMessage(fiftyEightMegabytes);
        var withoutSize = MainPrintConfirmation.BuildMessage(null);

        Assert.Equal(
            string.Format(CultureInfo.CurrentCulture, "Printing renders every page of this large file ({0}). It can take several minutes and use several GB of memory. Continue?", "58 MB"),
            withSize);
        Assert.Equal("Printing renders every page of this large file. It can take several minutes and use several GB of memory. Continue?", withoutSize);
    }

    private ServiceProvider BuildProvider() =>
        MainPrintComposition.Build(folder, new LifetimeSurfaces(), new LifetimeDocumentReader(new LifetimeTracker()), new MainPrintSpies());

    private string WriteDocument()
    {
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path, DocumentMarkdown);
        return path;
    }
}
