using System.Windows;

namespace cMdViewer.Views;

/// <summary>The main window's opening size and minimum size after fitting them into a monitor's work area.</summary>
public readonly record struct MainWindowFit(Size Size, Size MinSize)
{
    /// <summary>Neither size exceeds the work area, so a centred window keeps its title bar on screen; an empty work area means unknown.</summary>
    public static MainWindowFit Into(Size saved, Size minimum, Size workArea)
    {
        if (workArea.IsEmpty || !(workArea.Width > 0 && workArea.Height > 0))
        {
            return new MainWindowFit(saved, minimum);
        }

        var minSize = new Size(Math.Min(minimum.Width, workArea.Width), Math.Min(minimum.Height, workArea.Height));
        var size = new Size(FitLength(saved.Width, minSize.Width, workArea.Width), FitLength(saved.Height, minSize.Height, workArea.Height));
        return new MainWindowFit(size, minSize);
    }

    // A length that is not a usable number stays as it is, so the window keeps its default size.
    private static double FitLength(double saved, double minimum, double available) =>
        double.IsFinite(saved) && saved > 0 ? Math.Clamp(saved, minimum, available) : saved;
}
