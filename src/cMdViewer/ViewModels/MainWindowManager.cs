using cMdViewer.Core.Settings;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

/// <summary>Decides which window and tab each opened document goes to, and tracks the open windows and the active one.</summary>
public sealed class MainWindowManager
{
    private readonly ISettingsService settings;
    private readonly IMainWindowFactory windowFactory;
    private readonly List<MainWindowViewModel> windows = [];
    private MainWindowViewModel? active;

    public MainWindowManager(ISettingsService settings, IMainWindowFactory windowFactory)
    {
        this.settings = settings;
        this.windowFactory = windowFactory;
    }

    public IReadOnlyList<MainWindowViewModel> Windows => windows;

    public Task StartAsync(IReadOnlyList<string> paths)
    {
        if (windows.Count > 0)
        {
            throw new InvalidOperationException("The main windows are already started.");
        }

        return OpenAsync(paths, CreateWindow());
    }

    /// <summary>Routes every path before returning; the task only tracks the loads, which report their own failures.</summary>
    public Task OpenAsync(IReadOnlyList<string> paths, MainWindowViewModel? origin)
    {
        // A window that closed while its request was on the way can no longer take documents.
        var from = origin is not null && windows.Contains(origin) ? origin : null;
        if (paths.Count == 0)
        {
            Activate(TargetFor(from));
            return Task.CompletedTask;
        }

        var loads = new List<Task>(paths.Count);
        foreach (var path in paths)
        {
            loads.Add(Route(path, from));
        }

        return Task.WhenAll(loads);
    }

    private Task Route(string path, MainWindowViewModel? origin)
    {
        // Checked per path, so a duplicate later in the same batch finds the tab an earlier path started loading.
        foreach (var window in windows)
        {
            if (window.TrySelect(path))
            {
                AppStartupTrace.MarkWindow(AppStartupTrace.TabReselected, window);
                Activate(window);
                return Task.CompletedTask;
            }
        }

        var target = TargetFor(origin);
        var load = target.OpenAsync(path);
        Activate(target);
        return load;
    }

    /// <summary>Tab mode reuses the origin or active window; window mode reuses it only while its selected tab is empty.</summary>
    private MainWindowViewModel TargetFor(MainWindowViewModel? origin)
    {
        var candidate = origin ?? active;
        if (candidate is null)
        {
            return CreateWindow();
        }

        return settings.Current.OpenMode == OpenMode.NewTab || candidate.HasEmptySelectedTab ? candidate : CreateWindow();
    }

    private MainWindowViewModel CreateWindow()
    {
        var window = windowFactory.Create(active);
        window.OpenRequested += OnWindowOpenRequested;
        window.Activated += OnWindowActivated;
        window.Closed += OnWindowClosed;
        windows.Add(window);
        active = window;
        return window;
    }

    /// <summary>The window brought forward counts as active at once, as Windows may refuse it the foreground and never report it activated.</summary>
    private void Activate(MainWindowViewModel window)
    {
        active = window;
        window.Activate();
    }

    // OpenAsync reports its own failures, so the task can be dropped safely.
    private void OnWindowOpenRequested(object? sender, IReadOnlyList<string> paths) => _ = OpenAsync(paths, sender as MainWindowViewModel);

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (sender is not MainWindowViewModel window || !windows.Contains(window))
        {
            return;
        }

        active = window;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not MainWindowViewModel window)
        {
            return;
        }

        window.OpenRequested -= OnWindowOpenRequested;
        window.Activated -= OnWindowActivated;
        window.Closed -= OnWindowClosed;
        windows.Remove(window);
        if (ReferenceEquals(active, window))
        {
            active = windows.LastOrDefault();
        }
    }
}
