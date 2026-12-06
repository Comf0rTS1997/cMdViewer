using System.ComponentModel;
using System.Windows.Media;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class SettingsViewModelTests : IDisposable
{
    private const string MissingFont = "Font That Is Not Installed";
    private const string AccessDenied = "Access to the registry key is denied.";
    private const string NotRegistered = "Not registered";

    private static readonly IReadOnlyList<string> InstalledFonts = ["Arial", "Cascadia Code", "Consolas", "Segoe UI Variable Text"];
    private static readonly IReadOnlyList<string> InstalledMonospaceFonts = ["Cascadia Code", "Consolas"];
    private static readonly AppSettings Defaults = new();

    private readonly InMemorySettingsStore store = new(new AppSettings());
    private readonly SettingsService settings;
    private readonly FakeFileAssociationService registration = new();
    private readonly FileAssociationSynchronizer synchronizer;
    private readonly FakeLauncher launcher = new();
    private readonly FakeThemeService theme = new();

    public SettingsViewModelTests()
    {
        settings = new SettingsService(store);
        synchronizer = new FileAssociationSynchronizer(settings, registration);
        synchronizer.Start();
    }

    public void Dispose() => settings.Dispose();

    [Fact]
    public void Defaults_RegisterAssociations_FollowSystemTheme_AndUseDefaultFonts()
    {
        using var viewModel = CreateViewModel();

        Assert.True(viewModel.RegisterFileAssociations);
        Assert.Equal(ThemeMode.System, viewModel.SelectedTheme);
        Assert.Equal(new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark }, viewModel.Themes.Select(option => option.Mode));
        Assert.Equal(Defaults.BodyFontFamily, viewModel.BodyFont);
        Assert.Equal(Defaults.CodeFontFamily, viewModel.CodeFont);
        Assert.Equal(Defaults.FontSize, viewModel.FontSize);
        Assert.Equal("100%", viewModel.ZoomText);
        Assert.False(viewModel.ResetZoomCommand.CanExecute(null));
        Assert.False(viewModel.HasAssociationError);
        Assert.Contains(".markdown", viewModel.AssociationStatusText);
    }

    [Fact]
    public void Constructing_DoesNotWriteSettings()
    {
        settings.Update(s => s with { BodyFontFamily = "arial" });
        var before = settings.Current;

        using var viewModel = CreateViewModel();

        Assert.Same(before, settings.Current);
        Assert.Equal("Arial", viewModel.BodyFont);
    }

    [Fact]
    public void EverySetter_WritesThroughToSettings()
    {
        using var viewModel = CreateViewModel();

        viewModel.SelectedTheme = ThemeMode.Dark;
        viewModel.BodyFont = "Arial";
        viewModel.CodeFont = "Consolas";
        viewModel.FontSize = 20;
        viewModel.RegisterFileAssociations = false;
        settings.Flush();

        var current = settings.Current;
        Assert.Equal(ThemeMode.Dark, current.Theme);
        Assert.Equal("Arial", current.BodyFontFamily);
        Assert.Equal("Consolas", current.CodeFontFamily);
        Assert.Equal(20, current.FontSize);
        Assert.False(current.RegisterFileAssociations);
        Assert.Equal(current, store.Saved);
    }

    [Theory]
    [InlineData(50, AppSettings.MaxFontSize)]
    [InlineData(2, AppSettings.MinFontSize)]
    [InlineData(18.5, 18.5)]
    public void FontSize_IsClampedToSupportedRange(double requested, double expected)
    {
        using var viewModel = CreateViewModel();

        viewModel.FontSize = requested;

        Assert.Equal(expected, viewModel.FontSize);
        Assert.Equal(expected, settings.Current.FontSize);
    }

    [Fact]
    public void FontSize_SnapsBack_WhenAlreadyAtTheLimit()
    {
        using var viewModel = CreateViewModel();
        viewModel.FontSize = AppSettings.MaxFontSize;

        viewModel.FontSize = AppSettings.MaxFontSize + 8;

        Assert.Equal(AppSettings.MaxFontSize, viewModel.FontSize);
    }

    [Fact]
    public void FontSize_UpdatesPreviewSizes()
    {
        using var viewModel = CreateViewModel();
        var changed = TrackChanges(viewModel);

        viewModel.FontSize = 20;

        Assert.Contains(nameof(SettingsViewModel.PreviewHeadingSize), changed);
        Assert.Contains(nameof(SettingsViewModel.PreviewCodeSize), changed);
        Assert.True(viewModel.PreviewHeadingSize > viewModel.FontSize);
        Assert.True(viewModel.PreviewCodeSize < viewModel.FontSize);
    }

    [Fact]
    public void ExternalSettingsChange_IsReflected_WithoutWritingBack()
    {
        using var viewModel = CreateViewModel();
        var changed = TrackChanges(viewModel);

        settings.Update(s => s with
        {
            Theme = ThemeMode.Dark,
            BodyFontFamily = "Arial",
            FontSize = 22,
            ZoomPercent = 150,
            RegisterFileAssociations = false,
        });

        var afterExternalChange = settings.Current;

        Assert.Equal(ThemeMode.Dark, viewModel.SelectedTheme);
        Assert.Equal("Arial", viewModel.BodyFont);
        Assert.Equal(22, viewModel.FontSize);
        Assert.Equal("150%", viewModel.ZoomText);
        Assert.False(viewModel.RegisterFileAssociations);
        Assert.True(viewModel.ResetZoomCommand.CanExecute(null));
        Assert.Contains(nameof(SettingsViewModel.SelectedTheme), changed);
        Assert.Contains(nameof(SettingsViewModel.ZoomText), changed);
        Assert.Same(afterExternalChange, settings.Current);
    }

    [Fact]
    public void OpenMode_StartsFromTheSettings_AndOffersWindowThenTab()
    {
        settings.Update(s => s with { OpenMode = OpenMode.NewTab });

        using var viewModel = CreateViewModel();

        Assert.Equal(OpenMode.NewTab, viewModel.SelectedOpenMode);
        Assert.Equal(new[] { OpenMode.NewWindow, OpenMode.NewTab }, viewModel.OpenModes.Select(option => option.Mode));
    }

    [Fact]
    public void ChoosingAnOpenMode_UpdatesTheLiveSettings()
    {
        using var viewModel = CreateViewModel();
        Assert.Equal(OpenMode.NewWindow, viewModel.SelectedOpenMode);

        viewModel.SelectedOpenMode = OpenMode.NewTab;

        Assert.Equal(OpenMode.NewTab, settings.Current.OpenMode);
    }

    [Fact]
    public void ExternalOpenModeChange_IsReflected_WithoutWritingBack()
    {
        using var viewModel = CreateViewModel();
        var changed = TrackChanges(viewModel);

        settings.Update(s => s with { OpenMode = OpenMode.NewTab });
        var afterExternalChange = settings.Current;

        Assert.Equal(OpenMode.NewTab, viewModel.SelectedOpenMode);
        Assert.Contains(nameof(SettingsViewModel.SelectedOpenMode), changed);
        Assert.Same(afterExternalChange, settings.Current);
    }

    [Fact]
    public void TheEditingDefaults_OpenFilesInTheRenderView_WithLineNumbersOn()
    {
        using var viewModel = CreateViewModel();

        Assert.Equal(DocumentViewMode.Render, viewModel.SelectedViewMode);
        Assert.True(viewModel.ShowLineNumbers);
        Assert.Equal(new[] { DocumentViewMode.Render, DocumentViewMode.Edit }, viewModel.ViewModes.Select(option => option.Mode));
    }

    [Fact]
    public void TheStartingViewAndLineNumbers_ComeFromTheSettings()
    {
        settings.Update(s => s with { DefaultViewMode = DocumentViewMode.Edit, ShowLineNumbers = false });

        using var viewModel = CreateViewModel();

        Assert.Equal(DocumentViewMode.Edit, viewModel.SelectedViewMode);
        Assert.False(viewModel.ShowLineNumbers);
    }

    [Fact]
    public void ChoosingTheEditView_UpdatesTheLiveSettings()
    {
        using var viewModel = CreateViewModel();

        viewModel.SelectedViewMode = DocumentViewMode.Edit;

        Assert.Equal(DocumentViewMode.Edit, settings.Current.DefaultViewMode);
    }

    [Fact]
    public void TurningLineNumbersOff_UpdatesTheLiveSettings()
    {
        using var viewModel = CreateViewModel();

        viewModel.ShowLineNumbers = false;

        Assert.False(settings.Current.ShowLineNumbers);
    }

    [Fact]
    public void AnExternalChangeOfTheEditingSettings_IsReflected_WithoutWritingBack()
    {
        using var viewModel = CreateViewModel();

        settings.Update(s => s with { DefaultViewMode = DocumentViewMode.Edit, ShowLineNumbers = false });
        var afterExternalChange = settings.Current;

        Assert.Equal(DocumentViewMode.Edit, viewModel.SelectedViewMode);
        Assert.False(viewModel.ShowLineNumbers);
        Assert.Same(afterExternalChange, settings.Current);
    }

    [Fact]
    public void TheRecentFilesSetting_StartsOn_AndFollowsTheSettings()
    {
        using var first = CreateViewModel();
        Assert.True(first.RecentFilesEnabled);

        settings.Update(s => s with { RecentFilesEnabled = false });
        using var second = CreateViewModel();

        Assert.False(second.RecentFilesEnabled);
    }

    [Fact]
    public void TurningTheRecentFilesOff_UpdatesTheLiveSettings_AndKeepsWhatWasRemembered()
    {
        settings.Update(s => s.WithRecentFile(@"C:\Docs\a.md"));
        using var viewModel = CreateViewModel();

        viewModel.RecentFilesEnabled = false;

        Assert.False(settings.Current.RecentFilesEnabled);
        Assert.Equal([@"C:\Docs\a.md"], settings.Current.RecentFiles);
    }

    [Fact]
    public void TheRecentFilesStatus_CountsWhatIsRemembered()
    {
        using var viewModel = CreateViewModel();
        Assert.Equal("There are no recent files to clear.", viewModel.RecentFilesStatusText);

        settings.Update(s => s.WithRecentFile(@"C:\Docs\a.md"));
        Assert.Equal("1 file is in the recent list.", viewModel.RecentFilesStatusText);

        settings.Update(s => s.WithRecentFile(@"C:\Docs\b.md").WithRecentFile(@"C:\Docs\c.md"));
        Assert.Equal("3 files are in the recent list.", viewModel.RecentFilesStatusText);
    }

    [Fact]
    public void ClearRecentFiles_EmptiesTheHistory_AndOnlyOffersToWhenThereIsSome()
    {
        using var viewModel = CreateViewModel();
        Assert.False(viewModel.ClearRecentFilesCommand.CanExecute(null));
        settings.Update(s => s.WithRecentFile(@"C:\Docs\a.md").WithRecentFile(@"C:\Docs\b.md"));
        Assert.True(viewModel.ClearRecentFilesCommand.CanExecute(null));

        viewModel.ClearRecentFilesCommand.Execute(null);

        Assert.Empty(settings.Current.RecentFiles);
        Assert.Equal(0, viewModel.RecentFilesCount);
        Assert.False(viewModel.ClearRecentFilesCommand.CanExecute(null));
        Assert.True(settings.Current.RecentFilesEnabled);
    }

    [Fact]
    public void ClearRecentFiles_AlsoWorksWhileTheListIsOff()
    {
        settings.Update(s => s.WithRecentFile(@"C:\Docs\a.md") with { RecentFilesEnabled = false });
        using var viewModel = CreateViewModel();
        Assert.True(viewModel.ClearRecentFilesCommand.CanExecute(null));

        viewModel.ClearRecentFilesCommand.Execute(null);

        Assert.Empty(settings.Current.RecentFiles);
        Assert.False(settings.Current.RecentFilesEnabled);
    }

    [Fact]
    public void ResetFonts_RestoresDefaultFontsAndSize_AndKeepsTheme()
    {
        using var viewModel = CreateViewModel();
        viewModel.SelectedTheme = ThemeMode.Light;
        viewModel.BodyFont = "Arial";
        viewModel.CodeFont = "Consolas";
        viewModel.FontSize = 24;

        viewModel.ResetFontsCommand.Execute(null);

        Assert.Equal(Defaults.BodyFontFamily, settings.Current.BodyFontFamily);
        Assert.Equal(Defaults.CodeFontFamily, settings.Current.CodeFontFamily);
        Assert.Equal(Defaults.FontSize, settings.Current.FontSize);
        Assert.Equal(Defaults.BodyFontFamily, viewModel.BodyFont);
        Assert.Equal(Defaults.FontSize, viewModel.FontSize);
        Assert.Equal(ThemeMode.Light, settings.Current.Theme);
    }

    [Fact]
    public void ResetZoom_ReturnsToDefaultZoom()
    {
        settings.Update(s => s with { ZoomPercent = 175 });
        using var viewModel = CreateViewModel();
        Assert.Equal("175%", viewModel.ZoomText);

        viewModel.ResetZoomCommand.Execute(null);

        Assert.Equal(AppSettings.DefaultZoomPercent, settings.Current.ZoomPercent);
        Assert.Equal("100%", viewModel.ZoomText);
        Assert.False(viewModel.ResetZoomCommand.CanExecute(null));
    }

    [Fact]
    public void SavedFontThatIsNotInstalled_StaysListedAndSelected()
    {
        settings.Update(s => s with { BodyFontFamily = MissingFont });

        using var viewModel = CreateViewModel();

        Assert.Equal(MissingFont, viewModel.BodyFont);
        Assert.Equal(MissingFont, viewModel.BodyFonts[0]);
        Assert.Equal(InstalledFonts.Count + 1, viewModel.BodyFonts.Count);
        Assert.Equal(MissingFont, settings.Current.BodyFontFamily);
    }

    [Fact]
    public void FontLists_UseMonospaceFontsForCode()
    {
        using var viewModel = CreateViewModel();

        Assert.Equal(InstalledFonts, viewModel.BodyFonts);
        Assert.Equal(InstalledMonospaceFonts, viewModel.CodeFonts);
    }

    [Fact]
    public void CodeFonts_FallBackToAllFonts_WhenNoMonospaceFontIsKnown()
    {
        using var viewModel = CreateViewModel(new FakeFontCatalog(InstalledFonts, []));

        Assert.Equal(InstalledFonts, viewModel.CodeFonts);
    }

    [Fact]
    public void EmptyFontSelection_IsIgnored()
    {
        using var viewModel = CreateViewModel();

        viewModel.BodyFont = null!;
        viewModel.CodeFont = string.Empty;

        Assert.Equal(Defaults.BodyFontFamily, settings.Current.BodyFontFamily);
        Assert.Equal(Defaults.CodeFontFamily, settings.Current.CodeFontFamily);
    }

    [Fact]
    public void AssociationToggle_RegistersAndUnregisters()
    {
        using var viewModel = CreateViewModel();
        Assert.Equal(1, registration.RegisterCount);

        viewModel.RegisterFileAssociations = false;

        Assert.Equal(1, registration.UnregisterCount);
        Assert.Equal(NotRegistered, viewModel.AssociationStatusText);

        viewModel.RegisterFileAssociations = true;

        Assert.Equal(2, registration.RegisterCount);
        Assert.Contains(".md", viewModel.AssociationStatusText);
        Assert.False(viewModel.HasAssociationError);
    }

    [Fact]
    public void AssociationFailure_ShowsError_UntilTheNextSuccessfulSync()
    {
        using var viewModel = CreateViewModel();
        registration.Failure = new UnauthorizedAccessException(AccessDenied);

        viewModel.RegisterFileAssociations = false;

        Assert.True(viewModel.HasAssociationError);
        Assert.Equal(AccessDenied, viewModel.AssociationError);

        registration.Failure = null;
        viewModel.RegisterFileAssociations = true;

        Assert.False(viewModel.HasAssociationError);
        Assert.Null(viewModel.AssociationError);
    }

    [Fact]
    public void OpenDefaultApps_AsksTheLauncher()
    {
        using var viewModel = CreateViewModel();

        viewModel.OpenDefaultAppsCommand.Execute(null);

        Assert.Equal(1, launcher.DefaultAppsRequests);
    }

    [Fact]
    public void OpenDefaultApps_ShowsLaunchFailureAsError()
    {
        using var viewModel = CreateViewModel();
        launcher.Failure = new Win32Exception(AccessDenied);

        viewModel.OpenDefaultAppsCommand.Execute(null);

        Assert.Equal(AccessDenied, viewModel.AssociationError);
    }

    [Fact]
    public void ThemeChange_UpdatesPreviewSurface()
    {
        using var viewModel = CreateViewModel();
        Assert.Equal(theme.Surface, viewModel.PreviewSurfaceColor);

        theme.Surface = Colors.Black;
        theme.RaiseChanged();

        Assert.Equal(Colors.Black, viewModel.PreviewSurfaceColor);
    }

    [Fact]
    public void Dispose_StopsFollowingSettingsAndServices()
    {
        var viewModel = CreateViewModel();

        viewModel.Dispose();
        settings.Update(s => s with { Theme = ThemeMode.Dark });
        theme.Surface = Colors.Black;
        theme.RaiseChanged();

        Assert.Equal(ThemeMode.System, viewModel.SelectedTheme);
        Assert.NotEqual(Colors.Black, viewModel.PreviewSurfaceColor);
        Assert.False(theme.HasSubscribers);
    }

    private SettingsViewModel CreateViewModel() => CreateViewModel(new FakeFontCatalog(InstalledFonts, InstalledMonospaceFonts));

    private SettingsViewModel CreateViewModel(IFontCatalog fonts) => new(settings, fonts, synchronizer, launcher, theme);

    private static List<string?> TrackChanges(INotifyPropertyChanged source)
    {
        var changed = new List<string?>();
        source.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        return changed;
    }

    private sealed class FakeFontCatalog(IReadOnlyList<string> bodyFonts, IReadOnlyList<string> monospaceFonts) : IFontCatalog
    {
        public IReadOnlyList<string> BodyFonts { get; } = bodyFonts;

        public IReadOnlyList<string> MonospaceFonts { get; } = monospaceFonts;

        public Task WarmUpAsync() => Task.CompletedTask;
    }

    private sealed class FakeFileAssociationService : IFileAssociationService
    {
        public bool IsRegistered { get; private set; }

        public bool HasRegistration => IsRegistered;

        public int RegisterCount { get; private set; }

        public int UnregisterCount { get; private set; }

        public Exception? Failure { get; set; }

        public void Register()
        {
            ThrowIfFailing();
            RegisterCount++;
            IsRegistered = true;
        }

        public void Unregister()
        {
            ThrowIfFailing();
            UnregisterCount++;
            IsRegistered = false;
        }

        private void ThrowIfFailing()
        {
            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }

    private sealed class FakeLauncher : IExternalLauncher
    {
        public int DefaultAppsRequests { get; private set; }

        public Exception? Failure { get; set; }

        public bool TryOpenUri(Uri uri) => false;

        public void ShowInFolder(string path)
        {
        }

        public void OpenDefaultAppsSettings()
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            DefaultAppsRequests++;
        }
    }
}
