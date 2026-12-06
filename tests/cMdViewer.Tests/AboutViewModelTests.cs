using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class AboutViewModelTests
{
    private static readonly Uri ProjectLink = new("https://example.org/project");

    private readonly FakeExternalLauncher launcher = new();
    private readonly FakeAboutNoticeCatalog catalog = new();

    [Fact]
    public void TheIdentity_IsTheProductAndItsVersionWithoutBuildMetadata()
    {
        var viewModel = CreateViewModel();

        Assert.Equal(AppIdentity.Name, viewModel.ProductName);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.Description));
        Assert.False(string.IsNullOrWhiteSpace(viewModel.Version));
        Assert.DoesNotContain('+', viewModel.Version);
        Assert.StartsWith("Copyright", viewModel.Copyright);
    }

    [Fact]
    public void TheApplicationNotice_IsTheCatalogsLicense_WithTheCopyrightAsItsSummary()
    {
        var viewModel = CreateViewModel();

        Assert.Equal(catalog.Application.Text, viewModel.Application.Text);
        Assert.Equal(catalog.Application.License, viewModel.Application.License);
        Assert.Equal(viewModel.Copyright, viewModel.Application.Summary);
    }

    [Fact]
    public void TheThirdPartyNotices_AreTheCatalogsList()
    {
        var viewModel = CreateViewModel();

        Assert.Same(catalog.ThirdParty, viewModel.ThirdParty);
    }

    [Fact]
    public void OpenLink_OpensTheAddressThroughTheLauncher()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenLinkCommand.Execute(ProjectLink);

        Assert.Equal([ProjectLink], launcher.OpenedUris);
    }

    [Fact]
    public void OpenLink_FailsLoudlyWhenTheLauncherRefusesTheAddress()
    {
        launcher.AcceptsUris = false;
        var viewModel = CreateViewModel();

        Assert.Throws<InvalidOperationException>(() => viewModel.OpenLinkCommand.Execute(ProjectLink));
    }

    private AboutViewModel CreateViewModel() => new(catalog, launcher);

    private sealed class FakeAboutNoticeCatalog : IAboutNoticeCatalog
    {
        public AboutNotice Application { get; } = new(AppIdentity.Name, string.Empty, "MIT", null, string.Empty, "The license of the app.");

        public IReadOnlyList<AboutNotice> ThirdParty { get; } =
        [
            new("Library", "Does things", "MIT", ProjectLink, string.Empty, "The license of the library."),
        ];

        public AboutNotice LoadApplication() => Application;

        public IReadOnlyList<AboutNotice> LoadThirdParty() => ThirdParty;
    }
}
