namespace cMdViewer.Services;

public interface IAboutNoticeCatalog
{
    /// <summary>Reads the license of the application itself.</summary>
    AboutNotice LoadApplication();

    /// <summary>Reads the license of every piece of third-party software the application ships, sorted by name.</summary>
    IReadOnlyList<AboutNotice> LoadThirdParty();
}
