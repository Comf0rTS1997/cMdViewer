using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Infrastructure;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer;

public partial class App : Application
{
    internal const string StartupSource = "Startup";
    internal const int CrashExitCode = 1;

    private const string CrashLogFileName = "crash.log";
    private const string CrashTimestampFormat = "yyyy-MM-dd HH:mm:ss zzz";
    private const string OpenRequestSource = "Open request";
    private const string DispatcherSource = "Dispatcher";
    private const string DomainSource = "AppDomain";
    private const string BackgroundTaskSource = "Background task";
    private const int MaxCrashLogCharacters = 256 * 1024;

    // Bounds how long the first window may wait for the browser warm-up, should the environment be slow to come up.
    private static readonly TimeSpan BrowserWarmUpWait = TimeSpan.FromMilliseconds(100);

    private readonly SingleInstanceCoordinator? coordinator;
    private readonly IReadOnlyList<string> startupPaths;
    private readonly TaskCompletionSource windowsStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IServiceProvider? serviceProvider;
    private ISettingsService? settings;
    private MainWindowManager? windows;

    /// <summary>Takes the coordinator already made primary, or none when no running instance answered; paths are full paths.</summary>
    public App(SingleInstanceCoordinator? coordinator, IReadOnlyList<string> startupPaths)
    {
        // The entry point calls InitializeComponent next, so App.xaml's resource load shows up as its own span.
        AppStartupTrace.Mark(AppStartupTrace.AppConstructed);
        this.coordinator = coordinator;
        this.startupPaths = startupPaths;
        if (coordinator is null)
        {
            return;
        }

        // Requests are marshalled onto the dispatcher, so they run once it pumps and then wait for the first window.
        coordinator.OpenRequested += OnOpenRequested;
        coordinator.StartServing();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        AppStartupTrace.Mark(AppStartupTrace.Startup);
        base.OnStartup(e);
        RegisterCrashHandlers();
        SessionEnding += OnSessionEnding;
        _ = RunGuardedAsync(StartAsync, StartupSource);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppStartupTrace.Mark(AppStartupTrace.Exiting);
        AppStartupTrace.Flush();
        settings?.Flush();
        coordinator?.Dispose();

        // The provider owns the theme, settings and browser environment services, so disposing it releases them; each window's scope went with its window.
        (serviceProvider as IDisposable)?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Shows the reason for a crash and where its details were logged; callable before the app exists.</summary>
    internal static void ReportCrash(string source, Exception exception)
    {
        var logNote = WriteCrashLog(source, exception);
        var text = $"{exception.Message}{Environment.NewLine}{Environment.NewLine}{logNote}";
        MessageBox.Show(text, AppIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows would otherwise close every window without asking, and unsaved edits would be lost.
        if (windows is { } manager && manager.Windows.Any(window => window.HasUnsavedChanges))
        {
            e.Cancel = true;
        }
    }

    private async Task StartAsync()
    {
        var provider = AppComposition.Build();
        AppStartupTrace.Mark(AppStartupTrace.ProviderBuilt);
        serviceProvider = provider;
        var browserWarmUp = provider.GetRequiredService<MarkdownSurfaceEnvironment>().WarmUpAsync();
        var rendererWarmUp = WarmUpRendererAsync(provider);
        StartServices(provider);

        // The spare browser view is only requested once this thread pumps the environment's callback, which the window build would hold up.
        await Task.WhenAny(browserWarmUp, Task.Delay(BrowserWarmUpWait));

        var manager = provider.GetRequiredService<MainWindowManager>();
        windows = manager;
        AppStartupTrace.Mark(AppStartupTrace.WindowsStarting);
        var documents = manager.StartAsync(startupPaths);
        windowsStarted.SetResult();
        await documents;
        AppStartupTrace.Mark(AppStartupTrace.DocumentsShown);

        // After the first documents, so neither a registry write nor the font scan competes with them, and before Settings is likely opened.
        provider.GetRequiredService<FileAssociationSynchronizer>().Start();
        AppStartupTrace.Mark(AppStartupTrace.AssociationsSynced);
        await Task.WhenAll(browserWarmUp, rendererWarmUp);
        AppStartupTrace.Flush();

        await AppFontWarmUp.RunAsync(provider.GetRequiredService<IFontCatalog>());
        AppStartupTrace.Mark(AppStartupTrace.FontsWarmed);
        AppStartupTrace.Flush();
    }

    /// <summary>Builds the Markdig pipeline on a worker thread, which the first tab would otherwise build on this one.</summary>
    private static Task WarmUpRendererAsync(IServiceProvider provider) => Task.Run(() =>
    {
        provider.GetRequiredService<IMarkdownDocumentRenderer>();
        AppStartupTrace.Mark(AppStartupTrace.RendererWarmed);
    });

    private void StartServices(IServiceProvider provider)
    {
        settings = provider.GetRequiredService<ISettingsService>();
        AppStartupTrace.Mark(AppStartupTrace.SettingsLoaded);
        provider.GetRequiredService<IThemeService>().Start();
        AppStartupTrace.Mark(AppStartupTrace.ThemeStarted);
    }

    private void OnOpenRequested(object? sender, IReadOnlyList<string> paths)
    {
        AppStartupTrace.Mark(AppStartupTrace.ForwardReceived, AppStartupTrace.FilesDetail, paths.Count);
        _ = Dispatcher.InvokeAsync(() => RunGuardedAsync(() => OpenForwardedAsync(paths), OpenRequestSource));
    }

    private async Task OpenForwardedAsync(IReadOnlyList<string> paths)
    {
        AppStartupTrace.Mark(AppStartupTrace.ForwardOpening);

        // Startup lets the dispatcher run once before the first window exists, so a request that arrives then waits for it.
        await windowsStarted.Task;

        // Once the last window has closed the app is shutting down, so a late request must not open a new one.
        if (windows is not { Windows.Count: > 0 } manager)
        {
            return;
        }

        await manager.OpenAsync(paths, null);
        AppStartupTrace.Mark(AppStartupTrace.ForwardShown);
        AppStartupTrace.Flush();
    }

    private async Task RunGuardedAsync(Func<Task> action, string source)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            // Top-level boundary: whatever escapes is reported and ends the app, never swallowed.
            ReportCrash(source, exception);
            Shutdown(CrashExitCode);
        }
    }

    private void RegisterCrashHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Handled only so the app can shut down in order and flush its settings; it never keeps running.
        e.Handled = true;
        ReportCrash(DispatcherSource, e.Exception);
        Shutdown(CrashExitCode);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception
            ?? new InvalidOperationException($"A non-exception object was thrown: {e.ExceptionObject}");
        ReportCrash(DomainSource, exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();

        // Finalizer thread must not block on a message box, so the report is shown from the UI thread.
        _ = Dispatcher.InvokeAsync(() => ReportCrash(BackgroundTaskSource, e.Exception));
    }

    private static string WriteCrashLog(string source, Exception exception)
    {
        var logPath = Path.Combine(AppComposition.DataDirectory, CrashLogFileName);
        var timestamp = DateTimeOffset.Now.ToString(CrashTimestampFormat, CultureInfo.InvariantCulture);
        var entry = $"[{timestamp}] {source}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}";
        try
        {
            Directory.CreateDirectory(AppComposition.DataDirectory);
            AppCrashLog.Append(logPath, entry, MaxCrashLogCharacters);
            return $"Details were written to {logPath}.";
        }
        catch (Exception writeFailure) when (writeFailure is IOException or UnauthorizedAccessException)
        {
            return $"The crash log {logPath} could not be written: {writeFailure.Message}";
        }
    }
}
