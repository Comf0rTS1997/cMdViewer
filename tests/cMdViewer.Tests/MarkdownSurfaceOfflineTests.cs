using System.Windows.Media;
using cMdViewer.Services;
using Microsoft.Web.WebView2.Core;

namespace cMdViewer.Tests;

/// <summary>Loads a page that names remote pictures, frames and styles, and checks the browser blocks every one of them.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceOfflineTests : IDisposable
{
    private const string TrackerHost = "tracker.invalid";
    private const string LocalPicture = "local.svg";
    private const string AppHost = "app.example";
    private const string LocalHostSuffix = ".local";

    private const string WatchViolations =
        "(() => { window.__violations = []; document.addEventListener('securitypolicyviolation', event => window.__violations.push(event.blockedURI)); })()";

    private const string LocalPictureLoaded =
        "[...document.querySelectorAll('#doc img')].some(image => image.src.endsWith('local.svg') && image.complete && image.naturalWidth > 0)";

    private const string BlockedCount = "window.__violations.length >= 4";

    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerOffline").FullName;

    public MarkdownSurfaceOfflineTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose() => Directory.Delete(folder, true);

    private string WriteDocument()
    {
        File.WriteAllText(Path.Combine(folder, LocalPicture), "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"120\" height=\"80\"><rect width=\"120\" height=\"80\" fill=\"#336699\"/></svg>");
        var path = Path.Combine(folder, "remote.md");
        File.WriteAllText(
            path,
            $"# Remote\n\n![local]({LocalPicture})\n\n![pixel](https://{TrackerHost}/pixel.png)\n\n<img src=\"https://{TrackerHost}/raw.png\">\n\n"
            + "<iframe src=\"https://www.youtube.com/embed/abc123\"></iframe>\n\n"
            + $"<div style=\"background-image:url(https://{TrackerHost}/style.png)\">styled</div>\n");
        return path;
    }

    private static bool IsOutsideTheApp(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && !uri.Host.Equals(AppHost, StringComparison.OrdinalIgnoreCase)
        && !uri.Host.EndsWith(LocalHostSuffix, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public Task APageThatNamesRemoteContent_BlocksAllOfIt_AndStillShowsTheLocalPicture() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var requested = new List<string>();
        host.WebView.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        host.WebView.CoreWebView2.WebResourceRequested += (_, e) => requested.Add(e.Request.Uri);
        await host.EvaluateAsync(WatchViolations);

        await host.ShowAsync(WriteDocument());
        await host.WaitUntilAsync(LocalPictureLoaded, "the local picture to load");
        await host.WaitUntilAsync(BlockedCount, "the remote content to be blocked");

        var blocked = (await host.EvaluateAsync("window.__violations")).EnumerateArray().Select(entry => entry.GetString()!).ToList();
        Assert.Contains(blocked, address => address.Contains($"{TrackerHost}/pixel.png"));
        Assert.Contains(blocked, address => address.Contains($"{TrackerHost}/raw.png"));
        Assert.Contains(blocked, address => address.Contains("youtube.com"));
        Assert.Contains(blocked, address => address.Contains($"{TrackerHost}/style.png"));
        Assert.DoesNotContain(requested, IsOutsideTheApp);
    });
}
