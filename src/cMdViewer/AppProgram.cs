using System.IO;
using System.Runtime.CompilerServices;
using cMdViewer.Infrastructure;

namespace cMdViewer;

/// <summary>Entry point that hands the files to a running instance before any WPF application type or resource loads.</summary>
public static class AppProgram
{
    private const int ForwardedExitCode = 0;

    [STAThread]
    public static int Main(string[] args)
    {
        AppStartupTrace.Mark(AppStartupTrace.MainEntered);
        AppLaunch? launch;
        try
        {
            launch = PrepareLaunch(args);
        }
        catch (Exception exception)
        {
            // Top-level boundary before the app exists: whatever escapes is reported and ends the process, never swallowed.
            ReportStartupCrash(exception);
            return App.CrashExitCode;
        }

        if (launch is null)
        {
            AppStartupTrace.Flush();
            return ForwardedExitCode;
        }

        return Run(launch);
    }

    /// <summary>Null when a running instance took the files; otherwise what this process starts with.</summary>
    private static AppLaunch? PrepareLaunch(IEnumerable<string> args)
    {
        var paths = ResolveFilePaths(args);
        var coordinator = new SingleInstanceCoordinator(AppIdentity.Name);
        if (coordinator.TryBecomePrimary())
        {
            AppStartupTrace.MarkPrimary(paths.Count);
            return new AppLaunch(coordinator, paths);
        }

        AppStartupTrace.MarkForwarding(paths.Count);
        var forwarded = coordinator.TryForward(paths);
        AppStartupTrace.Mark(forwarded ? AppStartupTrace.Forwarded : AppStartupTrace.ForwardFailed);
        coordinator.Dispose();

        // No instance answered, so this one starts on its own rather than dropping the files.
        return forwarded ? null : new AppLaunch(null, paths);
    }

    private static List<string> ResolveFilePaths(IEnumerable<string> args)
    {
        // Full paths, because the primary instance runs in a different working directory; a missing file still goes on, so the window can say why it did not open.
        return args.Where(arg => !string.IsNullOrWhiteSpace(arg)).Select(path => Path.GetFullPath(path)).ToList();
    }

    // Kept out of Main, so a forwarding launch never loads the application type and its resources.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(AppLaunch launch)
    {
        var app = new App(launch.Coordinator, launch.Paths);
        app.InitializeComponent();
        return app.Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReportStartupCrash(Exception exception) => App.ReportCrash(App.StartupSource, exception);

    private sealed record AppLaunch(SingleInstanceCoordinator? Coordinator, IReadOnlyList<string> Paths);
}
