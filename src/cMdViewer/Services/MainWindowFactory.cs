using System.Windows;
using System.Windows.Interop;
using cMdViewer.Infrastructure;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.Services;

/// <summary>Builds and shows each main window in its own scope, which its closing disposes along with every tab.</summary>
public sealed class MainWindowFactory : IMainWindowFactory
{
    private const double CascadeOffset = 32;

    private readonly IServiceScopeFactory scopes;
    private readonly Dictionary<MainWindowViewModel, MainWindow> windows = [];

    public MainWindowFactory(IServiceScopeFactory scopes)
    {
        this.scopes = scopes;
    }

    public MainWindowViewModel Create(MainWindowViewModel? cascadeFrom)
    {
        AppStartupTrace.Mark(AppStartupTrace.WindowCreating);
        var scope = scopes.CreateScope();
        MainWindow window;
        MainWindowViewModel viewModel;
        try
        {
            window = scope.ServiceProvider.GetRequiredService<MainWindow>();
            viewModel = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        }
        catch
        {
            // A window that was never built never closes, so whatever its scope already created is released here.
            scope.Dispose();
            throw;
        }

        Cascade(window, cascadeFrom);
        windows.Add(viewModel, window);
        window.Closed += (_, _) => Release(viewModel, scope);
        window.Show();
        AppStartupTrace.MarkWindow(AppStartupTrace.WindowShown, viewModel);
        return viewModel;
    }

    /// <summary>Offsets the new window from a restored source window, but only when it stays on that window's monitor; otherwise it opens centred.</summary>
    private void Cascade(MainWindow window, MainWindowViewModel? cascadeFrom)
    {
        if (cascadeFrom is null || !windows.TryGetValue(cascadeFrom, out var source) || source.WindowState != WindowState.Normal)
        {
            return;
        }

        var bounds = new Rect(source.Left + CascadeOffset, source.Top + CascadeOffset, window.Width, window.Height);
        var workArea = InfrastructureNativeMethods.GetWindowMonitorWorkArea(new WindowInteropHelper(source).Handle);
        if (workArea.IsEmpty || !workArea.Contains(bounds))
        {
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = bounds.Left;
        window.Top = bounds.Top;
    }

    private void Release(MainWindowViewModel viewModel, IServiceScope scope)
    {
        windows.Remove(viewModel);
        scope.Dispose();
    }
}
