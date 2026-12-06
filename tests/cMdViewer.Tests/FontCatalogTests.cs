using System.Windows.Threading;
using cMdViewer.Services;

namespace cMdViewer.Tests;

public sealed class FontCatalogTests
{
    private const string AlwaysInstalledMonospaceFont = "Consolas";

    private static readonly TimeSpan WarmUpTimeout = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task WarmUp_BuildsBothListsSoReadingThemLaterMeasuresNothing()
    {
        var catalog = new FontCatalog();

        await catalog.WarmUpAsync().WaitAsync(WarmUpTimeout);
        var (body, monospace, measuredWhileReading) = await ReadOnFreshThreadAsync(catalog);

        // Measuring text gives the measuring thread a WPF dispatcher, so none here means the warm-up did all the work.
        Assert.False(measuredWhileReading, "Reading the lists after the warm-up measured fonts again.");
        Assert.NotEmpty(body);
        Assert.Contains(AlwaysInstalledMonospaceFont, monospace);
        Assert.Subset(body.ToHashSet(), monospace.ToHashSet());
    }

    private static Task<(IReadOnlyList<string> Body, IReadOnlyList<string> Monospace, bool Measured)> ReadOnFreshThreadAsync(FontCatalog catalog)
    {
        var read = new TaskCompletionSource<(IReadOnlyList<string>, IReadOnlyList<string>, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var body = catalog.BodyFonts;
            var monospace = catalog.MonospaceFonts;
            read.SetResult((body, monospace, Dispatcher.FromThread(Thread.CurrentThread) is not null));
        })
        {
            IsBackground = true,
        };

        thread.Start();
        return read.Task.WaitAsync(WarmUpTimeout);
    }
}
