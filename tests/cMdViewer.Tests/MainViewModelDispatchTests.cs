using cMdViewer.Core.Settings;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Drives the view model through the real WPF dispatcher, where page callbacks arrive as dispatcher work.</summary>
[Collection(WpfCollection.Name)]
public sealed class MainViewModelDispatchTests : IDisposable
{
    private const string GuideMarkdown = "# Guide\n\nBody.\n";
    private const string CallbackReturned = "callback returned";
    private const string Resumed = "resumed";

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private readonly WpfAppFixture wpf;

    public MainViewModelDispatchTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
    }

    [Fact]
    public Task OpenShortcutFromPage_ShowsTheFileDialogOnlyAfterTheCallbackReturns() => wpf.RunAsync(async () =>
    {
        using var harness = new MainViewModelHarness(new AppSettings(), new UiDispatcher());
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        var insideCallback = false;
        var pickedInsideCallback = new List<bool>();
        var log = new OpenRequestLog();
        harness.ViewModel.OpenRequested += log.Record;
        harness.Dialogs.NextPick = path;
        harness.Dialogs.Picking = () => pickedInsideCallback.Add(insideCallback);

        insideCallback = true;
        harness.Surface.RaiseShortcut("open");
        insideCallback = false;
        await WaitUntilAsync(() => log.Requests.Count == 1);

        Assert.Equal(new[] { false }, pickedInsideCallback);
        log.AssertSingle(harness.ViewModel, [path]);
        Assert.Null(harness.ViewModel.DocumentPath);
    });

    [Fact]
    public Task RepeatedCloseTabShortcutFromPage_AsksToCloseTheWindowOnce() => wpf.RunAsync(async () =>
    {
        using var harness = new MainWindowHarness(new AppSettings(), new UiDispatcher());
        var window = harness.CreateWindow();
        var surface = harness.Tabs.SurfaceOf(Assert.Single(window.Tabs));
        var closeRequests = 0;

        // The view closes the window at once, which disposes its view model, as key repeat queues the next press.
        window.CloseRequested += (_, _) =>
        {
            closeRequests++;
            window.Dispose();
        };

        surface.RaiseShortcut("closeTab");
        surface.RaiseShortcut("closeTab");
        Assert.Equal(0, closeRequests);
        await WaitUntilAsync(() => closeRequests > 0);
        await harness.Dispatcher.YieldAsync();

        Assert.Equal(1, closeRequests);
    });

    [Fact]
    public Task YieldAsync_ResumesOnlyAfterTheRunningCallbackReturns() => wpf.RunAsync(async () =>
    {
        var ui = new UiDispatcher();
        var steps = new List<string>();

        var resuming = ResumeAfterYieldAsync(ui, steps);
        steps.Add(CallbackReturned);
        await resuming;

        Assert.Equal(new[] { CallbackReturned, Resumed }, steps);
    });

    [Fact]
    public async Task Run_FromAnotherThread_ExecutesOnTheUiThread()
    {
        var (ui, uiThreadId) = await wpf.RunAsync(() => (new UiDispatcher(), Environment.CurrentManagedThreadId));
        var ran = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        await Task.Run(() => ui.Run(() => ran.SetResult(Environment.CurrentManagedThreadId)));

        Assert.Equal(uiThreadId, await ran.Task.WaitAsync(WaitTimeout));
    }

    private static async Task ResumeAfterYieldAsync(IUiDispatcher ui, List<string> steps)
    {
        await ui.YieldAsync();
        steps.Add(Resumed);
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
