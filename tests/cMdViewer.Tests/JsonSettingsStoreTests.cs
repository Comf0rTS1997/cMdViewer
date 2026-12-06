using cMdViewer.Core.Settings;

namespace cMdViewer.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "cmdviewer-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public void Defaults_RegisterFileAssociations_AndFollowSystemTheme()
    {
        var settings = new JsonSettingsStore(Path.Combine(directory, "none.json")).Load();

        Assert.True(settings.RegisterFileAssociations);
        Assert.Equal(ThemeMode.System, settings.Theme);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips_AndClampsOutOfRangeValues()
    {
        var store = new JsonSettingsStore(Path.Combine(directory, "s.json"));
        store.Save(new AppSettings { Theme = ThemeMode.Dark, FontSize = 999, ZoomPercent = 1, RegisterFileAssociations = false });

        var loaded = store.Load();

        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        Assert.False(loaded.RegisterFileAssociations);
        Assert.Equal(AppSettings.MaxFontSize, loaded.FontSize);
        Assert.Equal(AppSettings.MinZoomPercent, loaded.ZoomPercent);
    }

    [Fact]
    public void OpenMode_RoundTrips_AndIsStoredByName()
    {
        var path = Path.Combine(directory, "s.json");
        var store = new JsonSettingsStore(path);
        store.Save(new AppSettings { OpenMode = OpenMode.NewTab });

        Assert.Contains("\"OpenMode\": \"NewTab\"", File.ReadAllText(path));
        Assert.Equal(OpenMode.NewTab, store.Load().OpenMode);
    }

    [Fact]
    public void FileWithoutOpenMode_OpensInANewWindow()
    {
        var path = Path.Combine(directory, "old.json");
        File.WriteAllText(path, "{ \"Theme\": \"Dark\" }");

        var loaded = new JsonSettingsStore(path).Load();

        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        Assert.Equal(OpenMode.NewWindow, loaded.OpenMode);
    }

    [Fact]
    public void TheEditingSettings_RoundTrip_AndTheViewIsStoredByName()
    {
        var path = Path.Combine(directory, "s.json");
        var store = new JsonSettingsStore(path);
        store.Save(new AppSettings { DefaultViewMode = DocumentViewMode.Edit, ShowLineNumbers = false });

        var loaded = store.Load();

        Assert.Contains("\"DefaultViewMode\": \"Edit\"", File.ReadAllText(path));
        Assert.Equal(DocumentViewMode.Edit, loaded.DefaultViewMode);
        Assert.False(loaded.ShowLineNumbers);
    }

    [Fact]
    public void FileFromBeforeEditing_OpensInTheRenderViewWithLineNumbers()
    {
        var path = Path.Combine(directory, "older.json");
        File.WriteAllText(path, "{ \"Theme\": \"Dark\" }");

        var loaded = new JsonSettingsStore(path).Load();

        Assert.Equal(DocumentViewMode.Render, loaded.DefaultViewMode);
        Assert.True(loaded.ShowLineNumbers);
    }

    [Fact]
    public void TheEditingSettings_CountWhenTwoSettingsAreCompared()
    {
        var baseline = new AppSettings();

        Assert.NotEqual(baseline, baseline with { DefaultViewMode = DocumentViewMode.Edit });
        Assert.NotEqual(baseline, baseline with { ShowLineNumbers = false });
        Assert.Equal(baseline, baseline with { });
    }

    [Fact]
    public void RecentFiles_AreRememberedByDefault_AndTheSettingRoundTrips()
    {
        var path = Path.Combine(directory, "recent.json");
        var store = new JsonSettingsStore(path);
        Assert.True(new AppSettings().RecentFilesEnabled);

        store.Save(new AppSettings { RecentFilesEnabled = false, RecentFiles = [@"C:\Docs\a.md"] });
        var loaded = store.Load();

        Assert.False(loaded.RecentFilesEnabled);
        Assert.Equal([@"C:\Docs\a.md"], loaded.RecentFiles);
    }

    [Fact]
    public void FileFromBeforeTheSetting_StillRemembersRecentFiles()
    {
        var path = Path.Combine(directory, "older-recent.json");
        File.WriteAllText(path, "{ \"RecentFiles\": [\"C:\\\\Docs\\\\a.md\"] }");

        var loaded = new JsonSettingsStore(path).Load();

        Assert.True(loaded.RecentFilesEnabled);
        Assert.Single(loaded.RecentFiles);
    }

    [Fact]
    public void CorruptFile_FallsBackToDefaults()
    {
        var path = Path.Combine(directory, "bad.json");
        File.WriteAllText(path, "{ not json");

        Assert.Equal(ThemeMode.System, new JsonSettingsStore(path).Load().Theme);
    }
}
