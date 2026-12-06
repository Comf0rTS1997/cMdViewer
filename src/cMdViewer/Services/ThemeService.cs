using System.Windows.Media;
using System.Windows.Threading;
using cMdViewer.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace cMdViewer.Services;

/// <summary>Applies the light/dark theme from settings and follows Windows when set to System.</summary>
public sealed class ThemeService : IThemeService, IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private static readonly Color LightSurface = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color DarkSurface = Color.FromRgb(0x20, 0x20, 0x20);

    private readonly ISettingsService settings;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

    public ThemeService(ISettingsService settings)
    {
        this.settings = settings;
    }

    public event EventHandler? Changed;

    public bool IsDark { get; private set; }

    public Color Accent => ApplicationAccentColorManager.PrimaryAccent;

    public Color Surface => IsDark ? DarkSurface : LightSurface;

    public void Start()
    {
        Apply();
        settings.Changed += OnSettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void Dispose()
    {
        settings.Changed -= OnSettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Previous.Theme != e.Current.Theme)
        {
            dispatcher.Invoke(Apply);
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && settings.Current.Theme == ThemeMode.System)
        {
            dispatcher.BeginInvoke(Apply);
        }
    }

    private void Apply()
    {
        IsDark = ResolveIsDark(settings.Current.Theme);
        ApplicationThemeManager.Apply(IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.Mica, true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool ResolveIsDark(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => false,
        ThemeMode.Dark => true,
        _ => IsSystemDark(),
    };

    private static bool IsSystemDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue(AppsUseLightThemeValue) is 0;
    }
}
