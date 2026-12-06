using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace cMdViewer.Views;

/// <summary>Floats the find box over the bottom centre of its placement target, where WebView2 would paint over any WPF element.</summary>
public sealed partial class MainFindPopup : Popup
{
    public static readonly DependencyProperty IsRequestedProperty = DependencyProperty.Register(
        nameof(IsRequested), typeof(bool), typeof(MainFindPopup), new PropertyMetadata(false, OnIsRequestedChanged));

    public static readonly DependencyProperty BottomOffsetProperty = DependencyProperty.Register(
        nameof(BottomOffset), typeof(double), typeof(MainFindPopup), new PropertyMetadata(0.0, OnBottomOffsetChanged));

    private const double RepositionNudge = 1;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;
    private const nint NotTopmostWindow = -2;
    private static readonly Size Unbounded = new(double.PositiveInfinity, double.PositiveInfinity);

    private Window? window;
    private FrameworkElement? area;

    public MainFindPopup()
    {
        Placement = PlacementMode.Center;
        StaysOpen = true;
        AllowsTransparency = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Opened += OnOpened;
    }

    /// <summary>Raised when the find box is asked to show or hide, whether or not it can be on screen right now.</summary>
    public event EventHandler? IsRequestedChanged;

    public bool IsRequested
    {
        get => (bool)GetValue(IsRequestedProperty);
        set => SetValue(IsRequestedProperty, value);
    }

    /// <summary>Gap between the bottom of the popup, shadow space included, and the bottom of the placement target.</summary>
    public double BottomOffset
    {
        get => (double)GetValue(BottomOffsetProperty);
        set => SetValue(BottomOffsetProperty, value);
    }

    /// <summary>How far up from the bottom of the placement target the card reaches, so the page can scroll its last lines above it.</summary>
    public double ReservedHeight => BottomOffset + MeasuredChildHeight() - ShadowSpaceAbove();

    /// <summary>Closes the popup and lets go of its window, for a view that is being thrown away.</summary>
    public void Detach()
    {
        IsOpen = false;
        ReleaseLogicalFocus();
        Track(null, null);
    }

    private static void OnIsRequestedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var popup = (MainFindPopup)sender;
        popup.UpdateIsOpen();
        popup.IsRequestedChanged?.Invoke(popup, EventArgs.Empty);
    }

    private static void OnBottomOffsetChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((MainFindPopup)sender).UpdateOffset();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Track(Window.GetWindow(this), PlacementTarget as FrameworkElement);
        UpdateIsOpen();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    // The card is not in the window's visual tree, so closing its tab never clears the window's logical focus and the window would keep the tab alive.
    private void ReleaseLogicalFocus()
    {
        if (window is null || Child is not Visual card)
        {
            return;
        }

        if (FocusManager.GetFocusedElement(window) is DependencyObject focused && (ReferenceEquals(focused, card) || card.IsAncestorOf(focused)))
        {
            FocusManager.SetFocusedElement(window, null);
        }
    }

    private void Track(Window? newWindow, FrameworkElement? newArea)
    {
        if (window is not null)
        {
            window.LocationChanged -= OnWindowMoved;
            window.StateChanged -= OnWindowStateChanged;
            window.DpiChanged -= OnWindowDpiChanged;
        }

        if (area is not null)
        {
            area.SizeChanged -= OnAreaSizeChanged;
            area.IsVisibleChanged -= OnAreaIsVisibleChanged;
        }

        window = newWindow;
        area = newArea;
        if (window is not null)
        {
            window.LocationChanged += OnWindowMoved;
            window.StateChanged += OnWindowStateChanged;
            window.DpiChanged += OnWindowDpiChanged;
        }

        if (area is not null)
        {
            area.SizeChanged += OnAreaSizeChanged;
            area.IsVisibleChanged += OnAreaIsVisibleChanged;
        }
    }

    // A minimized window hides only its own content, and a hidden tab keeps its popup open, so both close it here.
    private void UpdateIsOpen()
    {
        var canShow = IsRequested && area is { IsVisible: true } && window is { WindowState: not WindowState.Minimized };
        if (canShow)
        {
            UpdateOffset();
        }

        IsOpen = canShow;
    }

    private void UpdateOffset()
    {
        if (area is null)
        {
            return;
        }

        // Centre placement already centres the popup across the target, so only the drop to its bottom edge is added.
        VerticalOffset = ((area.ActualHeight - MeasuredChildHeight()) / 2) - BottomOffset;
    }

    private double MeasuredChildHeight()
    {
        if (Child is null)
        {
            return 0;
        }

        Child.Measure(Unbounded);
        return Child.DesiredSize.Height;
    }

    // The child's margin is see-through room for its shadow, which may overlap the page.
    private double ShadowSpaceAbove() => Child is FrameworkElement card ? card.Margin.Top : 0;

    // Popup has no public way to follow its target, but any offset change makes it place itself again.
    private void Reposition()
    {
        if (!IsOpen)
        {
            return;
        }

        var offset = HorizontalOffset;
        HorizontalOffset = offset + RepositionNudge;
        HorizontalOffset = offset;
    }

    private void OnWindowMoved(object? sender, EventArgs e) => Reposition();

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateIsOpen();

    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs e) => Reposition();

    private void OnAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateOffset();
        Reposition();
    }

    private void OnAreaIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateIsOpen();

    // WPF shows every popup above all other windows; owned by its window, it stays above that window without covering other apps.
    private void OnOpened(object? sender, EventArgs e)
    {
        if (Child is null || PresentationSource.FromVisual(Child) is not HwndSource source)
        {
            return;
        }

        if (!SetWindowPos(source.Handle, NotTopmostWindow, 0, 0, 0, 0, NoMove | NoSize | NoActivate))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
