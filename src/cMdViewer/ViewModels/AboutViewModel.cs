using System.Reflection;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

/// <summary>Backs the About window: the identity of the app, its own license and the licenses of the software it is built on.</summary>
public sealed partial class AboutViewModel
{
    private const char BuildMetadataSeparator = '+';

    private readonly IExternalLauncher launcher;

    public AboutViewModel(IAboutNoticeCatalog catalog, IExternalLauncher launcher)
    {
        this.launcher = launcher;

        var assembly = typeof(AboutViewModel).Assembly;
        ProductName = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? string.Empty;
        Description = assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? string.Empty;
        Copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
        Version = ReadVersion(assembly);

        Application = catalog.LoadApplication() with { Summary = Copyright };
        ThirdParty = catalog.LoadThirdParty();
    }

    public string ProductName { get; }

    public string Description { get; }

    public string Copyright { get; }

    public string Version { get; }

    public AboutNotice Application { get; }

    public IReadOnlyList<AboutNotice> ThirdParty { get; }

    // The notice list only holds https links, so a refusal means the list is wrong rather than something to hide.
    [RelayCommand]
    private void OpenLink(Uri link)
    {
        if (!launcher.TryOpenUri(link))
        {
            throw new InvalidOperationException($"The link {link} could not be opened.");
        }
    }

    private static string ReadVersion(Assembly assembly)
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
        var metadataStart = version.IndexOf(BuildMetadataSeparator);
        return metadataStart < 0 ? version : version[..metadataStart];
    }
}
