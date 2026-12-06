using System.Diagnostics;
using System.IO.Pipes;
using cMdViewer.Infrastructure;

namespace cMdViewer.Tests;

/// <summary>Runs on the WPF test thread because a mutex must be released by the thread that acquired it.</summary>
[Collection(WpfCollection.Name)]
public sealed class SingleInstanceCoordinatorTests : IDisposable
{
    private const string InstancePrefix = "cMdViewerTests.";

    // Backing off from 250 ms leaves three tries in this window, where a spinning loop makes thousands.
    private const int MaxFailuresWhileBackingOff = 5;

    private static readonly TimeSpan ObservationWindow = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    // Well inside the second instance's three-second connect timeout.
    private static readonly TimeSpan ServeDelay = TimeSpan.FromMilliseconds(300);
    private static readonly string[] ForwardedPaths = [@"C:\Docs\first.md", @"D:\Notes\second file.md"];

    private readonly WpfAppFixture wpf;

    public SingleInstanceCoordinatorTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
    }

    [Fact]
    public void PipeName_IsPerUserAndPerSession()
    {
        using var process = Process.GetCurrentProcess();

        Assert.Equal($"cMdViewer.{Environment.UserName}.{process.SessionId}", SingleInstanceCoordinator.PipeNameFor(AppIdentity.Name));
    }

    [Fact]
    public Task SecondInstance_ForwardsItsPathsToThePrimary() => wpf.RunAsync(async () =>
    {
        var instance = NewInstanceName();
        using var primary = new SingleInstanceCoordinator(instance);
        var received = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.OpenRequested += (_, paths) => received.TrySetResult(paths);
        Assert.True(primary.TryBecomePrimary());
        primary.StartServing();
        using var second = new SingleInstanceCoordinator(instance);

        Assert.False(second.TryBecomePrimary());
        Assert.True(second.TryForward(ForwardedPaths));

        Assert.Equal(ForwardedPaths, await received.Task.WaitAsync(WaitTimeout));
    });

    [Fact]
    public Task SecondInstance_ForwardingBeforeThePrimaryServes_WaitsAndArrives() => wpf.RunAsync(async () =>
    {
        var instance = NewInstanceName();
        using var primary = new SingleInstanceCoordinator(instance);
        var received = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.OpenRequested += (_, paths) => received.TrySetResult(paths);
        Assert.True(primary.TryBecomePrimary());
        using var second = new SingleInstanceCoordinator(instance);
        Assert.False(second.TryBecomePrimary());

        // The primary takes requests only once its app can route them, so an early second instance waits on the pipe.
        var forwarding = Task.Run(() => second.TryForward(ForwardedPaths));
        await Task.Delay(ServeDelay);
        Assert.False(forwarding.IsCompleted, "The forward finished before the primary served.");
        primary.StartServing();

        Assert.True(await forwarding.WaitAsync(WaitTimeout));
        Assert.Equal(ForwardedPaths, await received.Task.WaitAsync(WaitTimeout));
    });

    [Fact]
    public void StartServing_WithoutThePrimaryRole_Throws()
    {
        using var coordinator = new SingleInstanceCoordinator(NewInstanceName());

        Assert.Throws<InvalidOperationException>(coordinator.StartServing);
    }

    [Fact]
    public Task PipeServer_WhenItsNameIsTaken_BacksOffInsteadOfSpinning() => wpf.RunAsync(async () =>
    {
        var instance = NewInstanceName();
        await using var squatter = new NamedPipeServerStream(
            SingleInstanceCoordinator.PipeNameFor(instance), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var coordinator = new SingleInstanceCoordinator(instance);
        var failures = 0;
        coordinator.ServerFailed += (_, _) => Interlocked.Increment(ref failures);

        Assert.True(coordinator.TryBecomePrimary());
        coordinator.StartServing();
        await Task.Delay(ObservationWindow);

        Assert.InRange(Volatile.Read(ref failures), 1, MaxFailuresWhileBackingOff);
    });

    private static string NewInstanceName() => $"{InstancePrefix}{Guid.NewGuid():N}";
}
