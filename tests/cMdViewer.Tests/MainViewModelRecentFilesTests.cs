using cMdViewer.Core.Settings;

namespace cMdViewer.Tests;

public sealed class MainViewModelRecentFilesTests
{
    private const string GuideMarkdown = "# Intro\n\nSome text.\n";

    [Fact]
    public async Task OpeningADocument_RemembersIt_WhenTheListIsOn()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);

        await harness.ViewModel.OpenPathAsync(path);

        Assert.Equal([path], harness.Settings.Current.RecentFiles);
        Assert.Equal([path], harness.ViewModel.RecentFiles.Select(item => item.Path));
        Assert.True(harness.ViewModel.HasRecentFiles);
        Assert.True(harness.ViewModel.IsRecentFilesEnabled);
    }

    [Fact]
    public async Task OpeningADocument_RemembersNothing_WhenTheListIsOff()
    {
        using var harness = new MainViewModelHarness(new AppSettings { RecentFilesEnabled = false });
        var path = harness.WriteFile("guide.md", GuideMarkdown);

        await harness.ViewModel.OpenPathAsync(path);

        Assert.Empty(harness.Settings.Current.RecentFiles);
        Assert.False(harness.ViewModel.HasRecentFiles);
        Assert.False(harness.ViewModel.IsRecentFilesEnabled);
    }

    [Fact]
    public async Task TurningTheListOff_HidesWhatWasRemembered_AndTurningItOnShowsItAgain()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        await harness.ViewModel.OpenPathAsync(path);

        harness.Settings.Update(current => current with { RecentFilesEnabled = false });
        Assert.False(harness.ViewModel.HasRecentFiles);
        Assert.False(harness.ViewModel.IsRecentFilesEnabled);

        harness.Settings.Update(current => current with { RecentFilesEnabled = true });
        Assert.True(harness.ViewModel.HasRecentFiles);
        Assert.Equal([path], harness.ViewModel.RecentFiles.Select(item => item.Path));
    }

    [Fact]
    public async Task ClearingTheHistory_EmptiesTheMenuAtOnce()
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        harness.Settings.Update(current => current.WithoutRecentFiles());

        Assert.Empty(harness.ViewModel.RecentFiles);
        Assert.False(harness.ViewModel.HasRecentFiles);
    }

    [Fact]
    public async Task EachEntry_OpensItselfThroughTheViewModelsCommand()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        await harness.ViewModel.OpenPathAsync(path);

        var entry = Assert.Single(harness.ViewModel.RecentFiles);

        Assert.Same(harness.ViewModel.OpenRecentCommand, entry.OpenCommand);
    }

    [Fact]
    public void TheAppSettings_OnlyRememberAFile_WhileTheListIsOn()
    {
        var on = new AppSettings().WithRecentFile(@"C:\Docs\a.md");
        var off = new AppSettings { RecentFilesEnabled = false };

        Assert.Equal([@"C:\Docs\a.md"], on.RecentFiles);
        Assert.Same(off, off.WithRecentFile(@"C:\Docs\a.md"));
        Assert.Empty(on.WithoutRecentFiles().RecentFiles);
        Assert.NotEqual(on, on with { RecentFilesEnabled = false });
    }
}
