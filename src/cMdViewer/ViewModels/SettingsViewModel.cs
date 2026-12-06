using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Windows.Media;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

/// <summary>Backs the Settings window; every change is written to the live settings at once.</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private const string ZoomFormat = "{0}%";
    private const string ExtensionSeparator = ", ";
    private const string RegisteredStatusFormat = "Registered for {0} — choose " + AppIdentity.Name + " as the default in Windows Default apps.";
    private const string NotRegisteredStatus = "Not registered";
    private const string NoRecentFilesText = "There are no recent files to clear.";
    private const string OneRecentFileText = "1 file is in the recent list.";
    private const string RecentFilesFormat = "{0} files are in the recent list.";
    private const double PreviewHeadingScale = 1.5;
    private const double PreviewCodeScale = 0.875;

    private static readonly AppSettings Defaults = new();

    private static readonly string RegisteredStatus = string.Format(
        CultureInfo.CurrentCulture,
        RegisteredStatusFormat,
        string.Join(ExtensionSeparator, DocumentFileTypes.MarkdownExtensions));

    private readonly ISettingsService settings;
    private readonly FileAssociationSynchronizer associations;
    private readonly IExternalLauncher launcher;
    private readonly IThemeService theme;
    private readonly IReadOnlyList<string> installedBodyFonts;
    private readonly IReadOnlyList<string> installedCodeFonts;
    private bool isSyncing;

    public SettingsViewModel(ISettingsService settings, IFontCatalog fonts, FileAssociationSynchronizer associations, IExternalLauncher launcher, IThemeService theme)
    {
        this.settings = settings;
        this.associations = associations;
        this.launcher = launcher;
        this.theme = theme;
        installedBodyFonts = fonts.BodyFonts;
        installedCodeFonts = fonts.MonospaceFonts.Count > 0 ? fonts.MonospaceFonts : fonts.BodyFonts;
        BodyFonts = installedBodyFonts;
        CodeFonts = installedCodeFonts;

        SyncFrom(settings.Current);
        RefreshAssociationStatus();
        PreviewSurfaceColor = theme.Surface;

        settings.Changed += OnSettingsChanged;
        associations.StatusChanged += OnAssociationStatusChanged;
        theme.Changed += OnThemeChanged;
    }

    public IReadOnlyList<ThemeOption> Themes { get; } =
    [
        new(ThemeMode.System, "Use system setting"),
        new(ThemeMode.Light, "Light"),
        new(ThemeMode.Dark, "Dark"),
    ];

    [ObservableProperty]
    public partial ThemeMode SelectedTheme { get; set; }

    public IReadOnlyList<OpenModeOption> OpenModes { get; } =
    [
        new(OpenMode.NewWindow, "A new window"),
        new(OpenMode.NewTab, "A new tab"),
    ];

    [ObservableProperty]
    public partial OpenMode SelectedOpenMode { get; set; }

    public IReadOnlyList<ViewModeOption> ViewModes { get; } =
    [
        new(DocumentViewMode.Render, "Render view"),
        new(DocumentViewMode.Edit, "Edit view, beside the render view"),
    ];

    [ObservableProperty]
    public partial DocumentViewMode SelectedViewMode { get; set; }

    [ObservableProperty]
    public partial bool ShowLineNumbers { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> BodyFonts { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> CodeFonts { get; private set; }

    [ObservableProperty]
    public partial string BodyFont { get; set; }

    [ObservableProperty]
    public partial string CodeFont { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewHeadingSize))]
    [NotifyPropertyChangedFor(nameof(PreviewCodeSize))]
    public partial double FontSize { get; set; }

    public double MinFontSize => AppSettings.MinFontSize;

    public double MaxFontSize => AppSettings.MaxFontSize;

    public double PreviewHeadingSize => FontSize * PreviewHeadingScale;

    public double PreviewCodeSize => FontSize * PreviewCodeScale;

    [ObservableProperty]
    public partial Color PreviewSurfaceColor { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    [NotifyCanExecuteChangedFor(nameof(ResetZoomCommand))]
    public partial int ZoomPercent { get; private set; }

    public string ZoomText => string.Format(CultureInfo.CurrentCulture, ZoomFormat, ZoomPercent);

    [ObservableProperty]
    public partial bool RegisterFileAssociations { get; set; }

    [ObservableProperty]
    public partial bool RecentFilesEnabled { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearRecentFilesCommand))]
    [NotifyPropertyChangedFor(nameof(RecentFilesStatusText))]
    public partial int RecentFilesCount { get; private set; }

    public string RecentFilesStatusText => RecentFilesCount switch
    {
        0 => NoRecentFilesText,
        1 => OneRecentFileText,
        _ => string.Format(CultureInfo.CurrentCulture, RecentFilesFormat, RecentFilesCount),
    };

    [ObservableProperty]
    public partial string AssociationStatusText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAssociationError))]
    public partial string? AssociationError { get; private set; }

    public bool HasAssociationError => !string.IsNullOrEmpty(AssociationError);

    public void Dispose()
    {
        settings.Changed -= OnSettingsChanged;
        associations.StatusChanged -= OnAssociationStatusChanged;
        theme.Changed -= OnThemeChanged;
    }

    partial void OnSelectedThemeChanged(ThemeMode value) => Apply(s => s with { Theme = value });

    partial void OnSelectedOpenModeChanged(OpenMode value) => Apply(s => s with { OpenMode = value });

    partial void OnSelectedViewModeChanged(DocumentViewMode value) => Apply(s => s with { DefaultViewMode = value });

    partial void OnShowLineNumbersChanged(bool value) => Apply(s => s with { ShowLineNumbers = value });

    // A ComboBox briefly pushes null while its item list is swapped; that is not a user choice.
    partial void OnBodyFontChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        Apply(s => s with { BodyFontFamily = value });
    }

    partial void OnCodeFontChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        Apply(s => s with { CodeFontFamily = value });
    }

    partial void OnFontSizeChanged(double value) => Apply(s => s with { FontSize = value });

    partial void OnRegisterFileAssociationsChanged(bool value) => Apply(s => s with { RegisterFileAssociations = value });

    partial void OnRecentFilesEnabledChanged(bool value) => Apply(s => s with { RecentFilesEnabled = value });

    [RelayCommand(CanExecute = nameof(CanClearRecentFiles))]
    private void ClearRecentFiles() => Apply(s => s.WithoutRecentFiles());

    private bool CanClearRecentFiles() => RecentFilesCount > 0;

    [RelayCommand]
    private void ResetFonts() => Apply(s => s with
    {
        BodyFontFamily = Defaults.BodyFontFamily,
        CodeFontFamily = Defaults.CodeFontFamily,
        FontSize = Defaults.FontSize,
    });

    [RelayCommand(CanExecute = nameof(CanResetZoom))]
    private void ResetZoom() => Apply(s => s with { ZoomPercent = AppSettings.DefaultZoomPercent });

    private bool CanResetZoom() => ZoomPercent != AppSettings.DefaultZoomPercent;

    [RelayCommand]
    private void OpenDefaultApps()
    {
        try
        {
            launcher.OpenDefaultAppsSettings();
        }
        catch (Win32Exception exception)
        {
            AssociationError = exception.Message;
        }
    }

    // Re-reading after the update shows the normalized value even when the update changed nothing.
    private void Apply(Func<AppSettings, AppSettings> change)
    {
        if (isSyncing)
        {
            return;
        }

        settings.Update(change);
        SyncFrom(settings.Current);
    }

    [MemberNotNull(nameof(BodyFont), nameof(CodeFont))]
    private void SyncFrom(AppSettings current)
    {
        isSyncing = true;
        try
        {
            SelectedTheme = current.Theme;
            SelectedOpenMode = current.OpenMode;
            SelectedViewMode = current.DefaultViewMode;
            ShowLineNumbers = current.ShowLineNumbers;
            BodyFonts = FontsIncluding(BodyFonts, installedBodyFonts, current.BodyFontFamily);
            CodeFonts = FontsIncluding(CodeFonts, installedCodeFonts, current.CodeFontFamily);
            BodyFont = MatchFont(BodyFonts, current.BodyFontFamily);
            CodeFont = MatchFont(CodeFonts, current.CodeFontFamily);
            FontSize = current.FontSize;
            ZoomPercent = current.ZoomPercent;
            RegisterFileAssociations = current.RegisterFileAssociations;
            RecentFilesEnabled = current.RecentFilesEnabled;
            RecentFilesCount = current.RecentFiles.Count;
        }
        finally
        {
            isSyncing = false;
        }
    }

    [MemberNotNull(nameof(AssociationStatusText))]
    private void RefreshAssociationStatus()
    {
        AssociationStatusText = associations.IsRegistered ? RegisteredStatus : NotRegisteredStatus;
        AssociationError = associations.LastError;
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e) => SyncFrom(e.Current);

    private void OnAssociationStatusChanged(object? sender, EventArgs e) => RefreshAssociationStatus();

    private void OnThemeChanged(object? sender, EventArgs e) => PreviewSurfaceColor = theme.Surface;

    // A saved font that is no longer installed stays in the list so the selection never shows blank.
    private static IReadOnlyList<string> FontsIncluding(IReadOnlyList<string> shown, IReadOnlyList<string> installed, string font)
    {
        if (shown.Contains(font, StringComparer.OrdinalIgnoreCase))
        {
            return shown;
        }

        return installed.Contains(font, StringComparer.OrdinalIgnoreCase) ? installed : [font, .. installed];
    }

    private static string MatchFont(IReadOnlyList<string> fonts, string font) =>
        fonts.FirstOrDefault(candidate => string.Equals(candidate, font, StringComparison.OrdinalIgnoreCase)) ?? font;

    /// <summary>One entry of the theme picker.</summary>
    public sealed record ThemeOption(ThemeMode Mode, string DisplayName);

    /// <summary>One entry of the open mode picker.</summary>
    public sealed record OpenModeOption(OpenMode Mode, string DisplayName);

    /// <summary>One entry of the picker for the view a file opens in.</summary>
    public sealed record ViewModeOption(DocumentViewMode Mode, string DisplayName);
}
