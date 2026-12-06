using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using cMdViewer.Infrastructure;
using cMdViewer.ViewModels;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace cMdViewer.Views;

/// <summary>A main window holding document tabs; code here only wires window events to its view model.</summary>
public partial class MainWindow : FluentWindow
{
    private readonly MainWindowViewModel viewModel;
    private bool isCloseConfirmed;

    public MainWindow(MainWindowViewModel viewModel)
    {
        this.viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        RestoreWindowState();
        viewModel.ActivationRequested += OnActivationRequested;
        viewModel.CloseRequested += OnCloseRequested;
        viewModel.Tabs.CollectionChanged += OnTabsChanged;
        AppStartupTrace.MarkWindow(AppStartupTrace.WindowConstructed, viewModel);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(this);
        }

        Activate();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        viewModel.NotifyActivated();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        AppStartupTrace.MarkWindow(AppStartupTrace.WindowRendered, viewModel);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!isCloseConfirmed && viewModel.HasUnsavedChanges)
        {
            // Saving is asynchronous, so this close is stopped and made again once the edits are dealt with.
            e.Cancel = true;
            _ = ConfirmAndCloseAsync();
            return;
        }

        base.OnClosing(e);
        if (e.Cancel)
        {
            return;
        }

        var bounds = RestoreBounds.IsEmpty ? new Rect(0, 0, ActualWidth, ActualHeight) : RestoreBounds;
        viewModel.RememberWindowState(bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
    }

    protected override void OnClosed(EventArgs e)
    {
        viewModel.ActivationRequested -= OnActivationRequested;
        viewModel.CloseRequested -= OnCloseRequested;
        viewModel.Tabs.CollectionChanged -= OnTabsChanged;
        base.OnClosed(e);
    }

    private async Task ConfirmAndCloseAsync()
    {
        if (!await viewModel.ConfirmCloseAsync())
        {
            return;
        }

        isCloseConfirmed = true;
        Close();
    }

    /// <summary>CenterScreen never shrinks a window, so a size saved on a bigger screen would push the title bar above this one.</summary>
    private void RestoreWindowState()
    {
        var saved = new Size(viewModel.WindowWidth, viewModel.WindowHeight);
        var fit = MainWindowFit.Into(saved, new Size(MinWidth, MinHeight), InfrastructureNativeMethods.GetCursorMonitorWorkArea());
        MinWidth = fit.MinSize.Width;
        MinHeight = fit.MinSize.Height;
        if (IsUsableLength(fit.Size.Width) && IsUsableLength(fit.Size.Height))
        {
            Width = fit.Size.Width;
            Height = fit.Size.Height;
        }

        if (viewModel.IsWindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private static bool IsUsableLength(double value) => double.IsFinite(value) && value > 0;

    private void OnActivationRequested(object? sender, EventArgs e) => BringToFront();

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    /// <summary>Logical focus left on a closed tab's view would keep that whole tab alive for as long as this window lives.</summary>
    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is null || FocusManager.GetFocusedElement(this) is not Visual focused)
        {
            return;
        }

        if (e.OldItems.OfType<MainTab>().Any(tab => tab.View is Visual view && (ReferenceEquals(view, focused) || view.IsAncestorOf(focused))))
        {
            FocusManager.SetFocusedElement(this, null);
        }
    }

    private void OnTabStripSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A tab added just now only gets its header in the next layout pass, so the strip scrolls to it after that.
        Dispatcher.InvokeAsync(BringSelectedTabIntoView, DispatcherPriority.Loaded);
    }

    private void BringSelectedTabIntoView()
    {
        if (TabStrip.ItemContainerGenerator.ContainerFromItem(TabStrip.SelectedItem) is FrameworkElement tab)
        {
            tab.BringIntoView();
        }
    }

    /// <summary>The strip only scrolls sideways, so the wheel moves it along rather than doing nothing.</summary>
    private void OnTabStripMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer strip || strip.ScrollableWidth <= 0)
        {
            return;
        }

        strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths || viewModel.SelectedTab is not { } tab)
        {
            return;
        }

        e.Handled = true;
        await tab.Document.OpenDroppedAsync(paths);
    }
}
