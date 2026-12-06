using cMdViewer.Core.Settings;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

public sealed partial class MainViewModel
{
    private bool isModalPending;

    [RelayCommand]
    private void ToggleOutline() => ShowOutline = !ShowOutline;

    partial void OnShowOutlineChanged(bool value) => settings.Update(current => current with { ShowOutline = value });

    [RelayCommand]
    private void ZoomIn() => settings.Update(current => current with { ZoomPercent = ZoomLevels.Next(current.ZoomPercent) });

    [RelayCommand]
    private void ZoomOut() => settings.Update(current => current with { ZoomPercent = ZoomLevels.Previous(current.ZoomPercent) });

    [RelayCommand]
    private void ZoomReset() => settings.Update(current => current with { ZoomPercent = AppSettings.DefaultZoomPercent });

    private void StepZoom(int direction)
    {
        if (direction > 0)
        {
            ZoomIn();
        }
        else if (direction < 0)
        {
            ZoomOut();
        }
    }

    [RelayCommand]
    private void CycleTheme() => settings.Update(current => current with { Theme = NextTheme(current.Theme) });

    private static ThemeMode NextTheme(ThemeMode mode) => mode switch
    {
        ThemeMode.System => ThemeMode.Light,
        ThemeMode.Light => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    // ShowModalAsync already refuses a second dialog, so the button never greys out behind an open one.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task OpenSettingsAsync() => ShowModalAsync(windows.ShowSettings);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task OpenAboutAsync() => ShowModalAsync(windows.ShowAbout);

    // A windowed page only holds part of the file, so it prints through a window that renders all of it.
    [RelayCommand(CanExecute = nameof(HasDocument))]
    private Task PrintAsync() => IsWindowed && DocumentPath is { } path
        ? ShowModalAsync(() => windows.ShowPrintWindow(path))
        : surface.PrintAsync();

    private Task ShowModalAsync(Action show) => ShowModalAsync(() =>
    {
        show();
        return true;
    });

    /// <summary>A modal dialog runs its own message loop, which must not start inside the WebView2 callback that raised the command.</summary>
    private async Task<T?> ShowModalAsync<T>(Func<T> show)
    {
        // Key repeat can queue the same shortcut several times before the first dialog appears.
        if (isModalPending)
        {
            return default;
        }

        isModalPending = true;
        try
        {
            await ui.YieldAsync();
            return show();
        }
        finally
        {
            isModalPending = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private void ShowInFolder()
    {
        if (DocumentPath is null)
        {
            return;
        }

        launcher.ShowInFolder(DocumentPath);
    }

    [RelayCommand]
    private void DismissError() => ErrorMessage = null;
}
