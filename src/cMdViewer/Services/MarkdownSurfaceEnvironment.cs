using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace cMdViewer.Services;

/// <summary>The one WebView2 environment every reading surface shares, plus a spare browser view that launches the browser while the first window is built.</summary>
public sealed class MarkdownSurfaceEnvironment : IDisposable
{
    /// <summary>Long enough to cover a slow first window, short enough that an unused spare never lingers.</summary>
    public static readonly TimeSpan DefaultSpareLifetime = TimeSpan.FromSeconds(10);

    private const string ParkingWindowName = "cMdViewer browser warm-up";
    private const int ParkingWindowSize = 1;
    private const int OffScreenPosition = -32000;

    // Popup without WS_VISIBLE, kept off the taskbar and never activated.
    private const int PopupStyle = unchecked((int)0x80000000);
    private const int ToolWindowExtendedStyle = 0x00000080;
    private const int NoActivateExtendedStyle = 0x08000000;

    private readonly Func<Task<CoreWebView2Environment>> create;
    private readonly TimeSpan spareLifetime;
    private Task<CoreWebView2Environment>? environment;
    private HwndSource? parkingWindow;
    private CoreWebView2Controller? spare;
    private bool isSpareUnwanted;

    public MarkdownSurfaceEnvironment(string userDataFolder)
        : this(() => CoreWebView2Environment.CreateAsync(null, userDataFolder, MarkdownSurfaceOfflineOptions.Create()), DefaultSpareLifetime)
    {
    }

    public MarkdownSurfaceEnvironment(Func<Task<CoreWebView2Environment>> create, TimeSpan spareLifetime)
    {
        this.create = create;
        this.spareLifetime = spareLifetime;
    }

    public MarkdownSurfaceSpareState SpareState { get; private set; }

    /// <summary>The shared environment, on the UI thread only; a failed start is retried by the next caller, as when each surface started its own.</summary>
    public Task<CoreWebView2Environment> GetAsync()
    {
        if (environment is null || environment.IsFaulted || environment.IsCanceled)
        {
            environment = CreateAsync();
        }

        return environment;
    }

    /// <summary>Starts the environment and asks for the spare; completes once the browser launch is under way and never faults.</summary>
    public async Task WarmUpAsync()
    {
        if (SpareState != MarkdownSurfaceSpareState.None)
        {
            throw new InvalidOperationException("The browser is already warmed up.");
        }

        SpareState = MarkdownSurfaceSpareState.Requested;
        AppStartupTrace.Mark(AppStartupTrace.BrowserWarmUp);
        CoreWebView2Environment shared;
        try
        {
            shared = await GetAsync();
        }
        catch (Exception exception)
        {
            // Every surface reports this failure itself when it attaches, so the warm-up only notes it.
            FailSpare(exception);
            return;
        }

        if (isSpareUnwanted)
        {
            CloseSpare();
            return;
        }

        _ = KeepSpareAsync(shared);
    }

    /// <summary>Closes the spare once a real surface keeps the browser running; a spare still on its way closes as it arrives.</summary>
    public void ReleaseSpare()
    {
        isSpareUnwanted = true;
        if (SpareState != MarkdownSurfaceSpareState.Parked)
        {
            return;
        }

        CloseSpare();
    }

    public void Dispose() => ReleaseSpare();

    private async Task<CoreWebView2Environment> CreateAsync()
    {
        var created = await create();
        AppStartupTrace.Mark(AppStartupTrace.EnvironmentReady);
        return created;
    }

    /// <summary>Runs synchronously up to the controller request, then holds the spare until it is released or its lifetime ends.</summary>
    private async Task KeepSpareAsync(CoreWebView2Environment shared)
    {
        try
        {
            parkingWindow = CreateParkingWindow();
            var request = shared.CreateCoreWebView2ControllerAsync(parkingWindow.Handle);
            AppStartupTrace.Mark(AppStartupTrace.SpareStarted);
            spare = await request;
        }
        catch (Exception exception)
        {
            // Best effort: without the spare the first surface just starts the browser itself, so a failure is only reported.
            FailSpare(exception);
            return;
        }

        AppStartupTrace.Mark(AppStartupTrace.SpareReady);
        if (isSpareUnwanted)
        {
            CloseSpare();
            return;
        }

        SpareState = MarkdownSurfaceSpareState.Parked;
        await Task.Delay(spareLifetime);
        ReleaseSpare();
    }

    private static HwndSource CreateParkingWindow() => new(new HwndSourceParameters(ParkingWindowName)
    {
        Width = ParkingWindowSize,
        Height = ParkingWindowSize,
        PositionX = OffScreenPosition,
        PositionY = OffScreenPosition,
        WindowStyle = PopupStyle,
        ExtendedWindowStyle = ToolWindowExtendedStyle | NoActivateExtendedStyle,
    });

    private void CloseSpare()
    {
        try
        {
            spare?.Close();
        }
        catch (COMException exception)
        {
            // A spare whose browser process already exited is gone anyway, so only the report remains.
            Trace.TraceWarning($"Closing the WebView2 warm-up view failed: {exception.Message}");
        }

        spare = null;
        DisposeParkingWindow();
        SpareState = MarkdownSurfaceSpareState.Released;
        AppStartupTrace.Mark(AppStartupTrace.SpareReleased);
    }

    private void FailSpare(Exception exception)
    {
        Trace.TraceWarning($"Warming up WebView2 failed: {exception.Message}");
        AppStartupTrace.Mark(AppStartupTrace.SpareFailed);
        DisposeParkingWindow();
        SpareState = MarkdownSurfaceSpareState.Failed;
    }

    private void DisposeParkingWindow()
    {
        parkingWindow?.Dispose();
        parkingWindow = null;
    }
}
