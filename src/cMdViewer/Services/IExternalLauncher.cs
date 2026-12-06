namespace cMdViewer.Services;

public interface IExternalLauncher
{
    /// <summary>Opens http, https, or mailto links in the default handler; any other scheme is refused.</summary>
    bool TryOpenUri(Uri uri);

    void ShowInFolder(string path);

    void OpenDefaultAppsSettings();
}
