using cMdViewer.Core.Settings;
using cMdViewer.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace cMdViewer.ViewModels;

public sealed partial class MainViewModel
{
    private const double PercentPerUnit = 100.0;

    private void OnThemeChanged(object? sender, EventArgs e) => ui.Run(PushAppearance);

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e) => ui.Run(() => ApplySettingsChange(e.Previous, e.Current));

    private void ApplySettingsChange(AppSettings previous, AppSettings current)
    {
        if (previous.ZoomPercent != current.ZoomPercent)
        {
            ApplyZoom(current.ZoomPercent);
        }

        if (previous.Theme != current.Theme)
        {
            RefreshThemeDisplay(current.Theme);
        }

        if (HasFontChange(previous, current))
        {
            PushAppearance();
        }

        if (editor is not null && previous.ShowLineNumbers != current.ShowLineNumbers)
        {
            editor.ShowLineNumbers = current.ShowLineNumbers;
        }

        if (!previous.RecentFiles.SequenceEqual(current.RecentFiles))
        {
            RecentFiles = ToRecentItems(current.RecentFiles);
        }

        IsRecentFilesEnabled = current.RecentFilesEnabled;
        ShowOutline = current.ShowOutline;
    }

    private static bool HasFontChange(AppSettings previous, AppSettings current) =>
        previous.BodyFontFamily != current.BodyFontFamily
        || previous.CodeFontFamily != current.CodeFontFamily
        || !previous.FontSize.Equals(current.FontSize);

    private void PushAppearance()
    {
        var current = settings.Current;
        surface.ApplyAppearance(new SurfaceAppearance(
            theme.IsDark,
            current.BodyFontFamily,
            current.CodeFontFamily,
            current.FontSize,
            theme.Accent,
            theme.Surface));
        editor?.ApplyAppearance(CreateEditorAppearance());
    }

    private void ApplyZoom(int percent)
    {
        ZoomPercent = percent;
        surface.ZoomFactor = percent / PercentPerUnit;
        editor?.ApplyAppearance(CreateEditorAppearance());
    }

    private void RefreshThemeDisplay(ThemeMode mode)
    {
        ThemeSymbol = mode switch
        {
            ThemeMode.Light => SymbolRegular.WeatherSunny24,
            ThemeMode.Dark => SymbolRegular.WeatherMoon24,
            _ => SymbolRegular.Desktop24,
        };

        ThemeToolTip = $"Theme: {mode} — click to change";
    }

    private IReadOnlyList<RecentFileItem> ToRecentItems(IReadOnlyList<string> paths) =>
        paths.Select(path => new RecentFileItem(path, OpenRecentCommand)).ToArray();
}
