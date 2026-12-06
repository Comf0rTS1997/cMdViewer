using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using Microsoft.Web.WebView2.Core;
using InfoBar = Wpf.Ui.Controls.InfoBar;
using MessageBox = System.Windows.MessageBox;

namespace cMdViewer.Views;

/// <summary>One tab's reading view; code here only wires view events to the tab's view model and reading surface.</summary>
public partial class MainDocumentView : UserControl, IDisposable
{
    private const string WebViewRuntimeMissingMessage =
        "Microsoft Edge WebView2 Runtime is required: https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    // InfoBar raises no close event, so its IsOpen flip is the only signal that the user dismissed the error.
    private static readonly DependencyPropertyDescriptor ErrorBarIsOpenDescriptor =
        DependencyPropertyDescriptor.FromProperty(InfoBar.IsOpenProperty, typeof(InfoBar));

    private readonly MainViewModel viewModel;
    private readonly MarkdownSurface surface;
    // A click on the button that also closes the popup, because it is outside it, must not open it again.
    private static readonly TimeSpan ZoomPopupReopenGuard = TimeSpan.FromMilliseconds(250);

    private long zoomPopupClosedAt;
    private GridLength editorWidth = new(1, GridUnitType.Star);
    private GridLength previewWidth = new(1, GridUnitType.Star);
    private bool isEditorShown;
    private bool isDisposed;

    public MainDocumentView(MainViewModel viewModel, MarkdownSurface surface)
    {
        this.viewModel = viewModel;
        this.surface = surface;
        InitializeComponent();
        FindPopup.IsRequestedChanged += OnFindPopupIsRequestedChanged;
        DataContext = viewModel;
        viewModel.FindFocusRequested += OnFindFocusRequested;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ErrorBarIsOpenDescriptor.AddValueChanged(ErrorBar, OnErrorBarIsOpenChanged);
        IsVisibleChanged += OnIsVisibleChanged;
        Loaded += OnLoaded;

        // WebView2 can start as soon as it has a window, so the attach overlaps the first layout instead of waiting for Loaded.
        PresentationSource.AddSourceChangedHandler(WebView, OnWebViewSourceChanged);
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        viewModel.FindFocusRequested -= OnFindFocusRequested;
        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        FindPopup.IsRequestedChanged -= OnFindPopupIsRequestedChanged;
        FindPopup.Detach();
        ErrorBarIsOpenDescriptor.RemoveValueChanged(ErrorBar, OnErrorBarIsOpenChanged);
        IsVisibleChanged -= OnIsVisibleChanged;
        Loaded -= OnLoaded;
        PresentationSource.RemoveSourceChangedHandler(WebView, OnWebViewSourceChanged);
        surface.Detach();
        WebView.Dispose();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        AppStartupTrace.MarkTab(AppStartupTrace.ViewLoaded, surface);
    }

    private async void OnWebViewSourceChanged(object sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null)
        {
            return;
        }

        PresentationSource.RemoveSourceChangedHandler(WebView, OnWebViewSourceChanged);
        AppStartupTrace.MarkTab(AppStartupTrace.ViewConnected, surface);
        try
        {
            await surface.AttachAsync(WebView);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            // The failure can arrive while the window is still inside Show, which must return before the window may close.
            await Dispatcher.Yield();
            ReportMissingRuntime();
        }
        catch (Exception) when (isDisposed)
        {
            // The tab closed while its reading surface was starting, so there is nothing left to attach or report.
            return;
        }
    }

    private void ReportMissingRuntime()
    {
        var window = Window.GetWindow(this);
        if (window is null)
        {
            MessageBox.Show(WebViewRuntimeMissingMessage, AppIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        MessageBox.Show(window, WebViewRuntimeMissingMessage, AppIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        window.Close();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        surface.SetVisible(IsVisible);
        if (!IsVisible || !viewModel.HasDocument)
        {
            return;
        }

        // Input priority runs after the tab switch has shown the page and laid it out.
        Dispatcher.InvokeAsync(FocusDocument, DispatcherPriority.Input);
    }

    private void FocusDocument()
    {
        if (isDisposed || !IsVisible)
        {
            return;
        }

        if (viewModel.Editor is { } editor)
        {
            editor.Focus();
            return;
        }

        surface.Focus();
    }

    private void OnZoomButtonClick(object sender, RoutedEventArgs e)
    {
        if (Stopwatch.GetElapsedTime(zoomPopupClosedAt) < ZoomPopupReopenGuard)
        {
            return;
        }

        ZoomPopup.IsOpen = true;
    }

    private void OnZoomPopupClosed(object? sender, EventArgs e) => zoomPopupClosedAt = Stopwatch.GetTimestamp();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsEditing))
        {
            ShowEditor(viewModel.IsEditing);
        }
    }

    /// <summary>The panes keep the split the reader dragged them to, from one editing session to the next.</summary>
    private void ShowEditor(bool show)
    {
        if (show == isEditorShown)
        {
            return;
        }

        isEditorShown = show;
        if (show)
        {
            EditorColumn.MinWidth = (double)FindResource("PaneMinWidth");
            EditorColumn.Width = editorWidth;
            PreviewColumn.Width = previewWidth;
            PaneSplitter.Visibility = Visibility.Visible;
            return;
        }

        editorWidth = EditorColumn.Width;
        previewWidth = PreviewColumn.Width;
        EditorColumn.MinWidth = 0;
        EditorColumn.Width = new GridLength(0);
        PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
        PaneSplitter.Visibility = Visibility.Collapsed;

        // The editor left the window with the keyboard focus, which would keep the whole control alive as the window's logical focus.
        Dispatcher.InvokeAsync(FocusDocument, DispatcherPriority.Input);
    }

    private void OnFindFocusRequested(object? sender, EventArgs e)
    {
        // Input priority runs after the binding has opened the find box and laid it out.
        Dispatcher.InvokeAsync(FocusFindBox, DispatcherPriority.Input);
    }

    private void FocusFindBox()
    {
        // A closed popup, such as one in a hidden tab, has no window to take the keys; focusing into it would only leave logical focus on it.
        if (!FindPopup.IsOpen)
        {
            return;
        }

        TakeKeyboardFromPage();
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void OnFindBoxGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!PageHasKeyboard())
        {
            return;
        }

        // A click into the box moves WPF focus only, so the page would go on receiving the keys typed next.
        Dispatcher.InvokeAsync(ReclaimFindBox, DispatcherPriority.Input);
    }

    private void ReclaimFindBox()
    {
        TakeKeyboardFromPage();
        FindBox.Focus();
    }

    // The popup never takes Win32 focus, so keys reach the box through this window, which a focused element here pulls back from the page.
    private void TakeKeyboardFromPage()
    {
        if (PageHasKeyboard())
        {
            FindButton.Focus();
        }
    }

    private bool PageHasKeyboard() => ((IKeyboardInputSink)WebView).HasFocusWithin();

    private void OnFindPopupIsRequestedChanged(object? sender, EventArgs e) =>
        surface.BottomInset = FindPopup.IsRequested ? FindPopup.ReservedHeight : 0;

    private void OnFindStatusUpdated(object? sender, DataTransferEventArgs e)
    {
        // WPF never raises live region events by itself, so screen readers would not hear the new match count.
        UIElementAutomationPeer.CreatePeerForElement(FindStatusText).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnErrorBarIsOpenChanged(object? sender, EventArgs e)
    {
        if (ErrorBar.IsOpen || !viewModel.HasError)
        {
            return;
        }

        viewModel.DismissErrorCommand.Execute(null);
    }

    private void OnOutlineSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OutlineList.SelectedItem is { } heading)
        {
            OutlineList.ScrollIntoView(heading);
        }
    }
}
