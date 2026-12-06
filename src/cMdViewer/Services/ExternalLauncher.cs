using System.Diagnostics;

namespace cMdViewer.Services;

public sealed class ExternalLauncher : IExternalLauncher
{
    private const string DefaultAppsUri = "ms-settings:defaultapps";

    private static readonly string[] AllowedSchemes = [Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeMailto];

    public bool TryOpenUri(Uri uri)
    {
        if (!AllowedSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        Shell(uri.AbsoluteUri);
        return true;
    }

    public void ShowInFolder(string path)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    public void OpenDefaultAppsSettings()
    {
        Shell(DefaultAppsUri);
    }

    private static void Shell(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }
}
