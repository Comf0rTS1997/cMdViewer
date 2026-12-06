using System.Runtime.InteropServices;
using System.Windows;

namespace cMdViewer.Infrastructure;

internal static partial class InfrastructureNativeMethods
{
    private const uint ShellAssociationChanged = 0x08000000;
    private const uint ShellNotifyIdList = 0;
    private const uint MonitorDefaultToNearest = 2;
    private const int EffectiveDpi = 0;
    private const int SuccessResult = 0;
    private const double DipsPerInch = 96;
    public const int AllowAnyProcess = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(uint eventId, uint flags, nint item1, nint item2);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(NativePoint point, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    public static void NotifyAssociationsChanged()
    {
        SHChangeNotify(ShellAssociationChanged, ShellNotifyIdList, nint.Zero, nint.Zero);
    }

    /// <summary>Work area of the monitor under the mouse, where a CenterScreen window opens, in device-independent units; empty when unknown.</summary>
    public static Size GetCursorMonitorWorkArea()
    {
        if (!GetCursorPos(out var cursor))
        {
            return Size.Empty;
        }

        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == nint.Zero || !GetMonitorInfo(monitor, ref info) || GetDpiForMonitor(monitor, EffectiveDpi, out var dpiX, out var dpiY) != SuccessResult)
        {
            return Size.Empty;
        }

        var work = info.Work;
        return new Size((work.Right - work.Left) * DipsPerInch / dpiX, (work.Bottom - work.Top) * DipsPerInch / dpiY);
    }

    /// <summary>Work area of the monitor showing the window, in the device-independent units of window positions; empty when unknown.</summary>
    public static Rect GetWindowMonitorWorkArea(nint window)
    {
        if (window == nint.Zero)
        {
            return Rect.Empty;
        }

        var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == nint.Zero || !GetMonitorInfo(monitor, ref info) || GetDpiForMonitor(monitor, EffectiveDpi, out var dpiX, out var dpiY) != SuccessResult)
        {
            return Rect.Empty;
        }

        var work = info.Work;
        var scaleX = DipsPerInch / dpiX;
        var scaleY = DipsPerInch / dpiY;
        return new Rect(work.Left * scaleX, work.Top * scaleY, (work.Right - work.Left) * scaleX, (work.Bottom - work.Top) * scaleY);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
