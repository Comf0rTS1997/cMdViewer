using System.IO;
using System.Windows.Media;
using cMdViewer.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace cMdViewer.Tests;

/// <summary>The shared WebView2 environment and the spare browser view that warms it up, in hidden hosts only.</summary>
[Collection(WpfCollection.Name)]
public sealed class MarkdownSurfaceEnvironmentTests : IDisposable
{
    private const string WebViewCategory = "WebView";
    private const string ProfileFolderName = "WebView2";

    private static readonly TimeSpan LongLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShortLifetime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerEnvironment").FullName;

    public MarkdownSurfaceEnvironmentTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    private string Profile => Path.Combine(folder, ProfileFolderName);

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task MissingRuntime_FailsEveryAttachWithTheRuntimeError_WhileTheWarmUpOnlyNotesIt() => wpf.RunAsync(async () =>
    {
        var attempts = 0;
        using var environment = new MarkdownSurfaceEnvironment(
            () =>
            {
                attempts++;
                return Task.FromException<CoreWebView2Environment>(new WebView2RuntimeNotFoundException());
            },
            LongLifetime);
        using var firstControl = new WebView2();
        using var secondControl = new WebView2();

        await environment.WarmUpAsync();
        await Assert.ThrowsAsync<WebView2RuntimeNotFoundException>(() => new MarkdownSurface(environment).AttachAsync(firstControl));
        await Assert.ThrowsAsync<WebView2RuntimeNotFoundException>(() => new MarkdownSurface(environment).AttachAsync(secondControl));

        // Each attach tries again, as each surface did when it created its own environment.
        Assert.Equal(3, attempts);
        Assert.Equal(MarkdownSurfaceSpareState.Failed, environment.SpareState);
    });

    [Fact]
    [Trait("Category", WebViewCategory)]
    public Task WarmUp_ParksASpareUntilTheFirstSurfaceIsReady_AndEverySurfaceSharesTheEnvironment() => wpf.RunAsync(async () =>
    {
        var created = 0;
        using var environment = new MarkdownSurfaceEnvironment(
            () =>
            {
                created++;
                return CoreWebView2Environment.CreateAsync(null, Profile);
            },
            LongLifetime);

        await environment.WarmUpAsync();
        var browserExited = await WatchBrowserExitAsync(environment);
        await WaitUntilAsync(() => environment.SpareState == MarkdownSurfaceSpareState.Parked, "the spare to be parked");
        await using (var first = await MarkdownSurfaceTestHost.CreateSharingAsync(environment, LightAppearance))
        {
            Assert.Equal(MarkdownSurfaceSpareState.Released, environment.SpareState);
            await using var second = await MarkdownSurfaceTestHost.CreateSharingAsync(environment, LightAppearance);
            Assert.Equal(first.WebView.CoreWebView2.BrowserProcessId, second.WebView.CoreWebView2.BrowserProcessId);
        }

        Assert.Equal(1, created);
        await browserExited.WaitAsync(WaitTimeout);
    });

    [Fact]
    [Trait("Category", WebViewCategory)]
    public Task WarmUp_WithoutAnySurface_ReleasesTheSpareAfterItsLifetime() => wpf.RunAsync(async () =>
    {
        using var environment = new MarkdownSurfaceEnvironment(() => CoreWebView2Environment.CreateAsync(null, Profile), ShortLifetime);

        await environment.WarmUpAsync();
        var browserExited = await WatchBrowserExitAsync(environment);

        // Only the lifetime can release it here, so the browser exits once the spare is closed.
        await WaitUntilAsync(() => environment.SpareState == MarkdownSurfaceSpareState.Released, "the spare's lifetime to end");
        await browserExited.WaitAsync(WaitTimeout);
    });

    [Fact]
    [Trait("Category", WebViewCategory)]
    public Task ReleaseSpare_BeforeTheSpareArrives_ClosesItAsItArrives() => wpf.RunAsync(async () =>
    {
        using var environment = new MarkdownSurfaceEnvironment(() => CoreWebView2Environment.CreateAsync(null, Profile), LongLifetime);

        await environment.WarmUpAsync();
        var browserExited = await WatchBrowserExitAsync(environment);
        environment.ReleaseSpare();
        Assert.Equal(MarkdownSurfaceSpareState.Requested, environment.SpareState);

        await WaitUntilAsync(() => environment.SpareState == MarkdownSurfaceSpareState.Released, "the late spare to close");
        await browserExited.WaitAsync(WaitTimeout);
    });

    private static async Task<Task> WatchBrowserExitAsync(MarkdownSurfaceEnvironment environment)
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (await environment.GetAsync()).BrowserProcessExited += (_, _) => exited.TrySetResult();
        return exited.Task;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}.");
            await Task.Delay(PollInterval);
        }
    }
}
