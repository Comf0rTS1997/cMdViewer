using System.Windows;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.Services;

/// <summary>Opens secondary windows as modal dialogs over the window the user is working in.</summary>
public sealed class WindowService : IWindowService
{
    private readonly IServiceProvider services;
    private readonly IMainPrintConfirmation printConfirmation;
    private readonly Action<Window> showDialog;

    public WindowService(IServiceProvider services, IMainPrintConfirmation printConfirmation)
        : this(services, printConfirmation, window => window.ShowDialog())
    {
    }

    /// <summary>Lets a test stand in for the modal message loop, which never returns until a user closes the window.</summary>
    internal WindowService(IServiceProvider services, IMainPrintConfirmation printConfirmation, Action<Window> showDialog)
    {
        this.services = services;
        this.printConfirmation = printConfirmation;
        this.showDialog = showDialog;
    }

    public void ShowSettings() => ShowInScope<SettingsWindow>();

    public void ShowAbout() => ShowInScope<AboutWindow>();

    public void ShowPrintWindow(string documentPath)
    {
        if (!printConfirmation.Confirm(FindOwner(null), documentPath))
        {
            return;
        }

        using var scope = services.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainPrintWindow>();
        var viewModel = scope.ServiceProvider.GetRequiredService<MainPrintViewModel>();

        // The load reports its own failures in the window, so the task can be dropped safely.
        _ = viewModel.RunAsync(documentPath);
        ShowOverOwner(window);
    }

    // A scope per dialog disposes its view model on close, which detaches it from the long-lived services.
    private void ShowInScope<TWindow>()
        where TWindow : Window
    {
        using var scope = services.CreateScope();
        ShowOverOwner(scope.ServiceProvider.GetRequiredService<TWindow>());
    }

    private void ShowOverOwner(Window window)
    {
        var owner = FindOwner(window);
        if (owner is not null)
        {
            window.Owner = owner;
        }

        showDialog(window);
    }

    /// <summary>Several main windows may be open, so the dialog goes over the active one, else over any shown main window.</summary>
    private static Window? FindOwner(Window? dialog)
    {
        var shown = Application.Current?.Windows.OfType<Window>().Where(window => !ReferenceEquals(window, dialog) && window.IsVisible).ToList() ?? [];
        return shown.Find(window => window.IsActive) ?? shown.OfType<MainWindow>().FirstOrDefault();
    }
}
