using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace cMdViewer.Services;

/// <summary>Reads the license texts that are embedded in the assembly, and only when the About window asks for them.</summary>
public sealed class AboutNoticeCatalog : IAboutNoticeCatalog
{
    private const string ResourcePrefix = "cMdViewer.Notices.";
    private const string ManifestResource = ResourcePrefix + "AboutNotices.json";
    private const string ApplicationResource = ResourcePrefix + "AboutNoticeCMdViewer.txt";
    private const string ApplicationLicense = "MIT";

    private static readonly Assembly Source = typeof(AboutNoticeCatalog).Assembly;
    private static readonly JsonSerializerOptions ManifestOptions = new() { PropertyNameCaseInsensitive = true };

    public AboutNotice LoadApplication() =>
        new(AppIdentity.Name, string.Empty, ApplicationLicense, null, string.Empty, ReadText(ApplicationResource));

    public IReadOnlyList<AboutNotice> LoadThirdParty()
    {
        var entries = JsonSerializer.Deserialize<AboutNoticeEntry[]>(ReadResource(ManifestResource), ManifestOptions)
            ?? throw new InvalidOperationException("The list of third-party notices is empty.");

        return entries.Select(ToNotice).OrderBy(notice => notice.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static AboutNotice ToNotice(AboutNoticeEntry entry)
    {
        var link = new Uri(entry.Link, UriKind.Absolute);
        if (link.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"The link of {entry.Name} must use https.");
        }

        return new AboutNotice(entry.Name, entry.Summary, entry.License, link, entry.Note ?? string.Empty, ReadText(ResourcePrefix + entry.File));
    }

    private static string ReadText(string resource) => AboutNoticeText.Reflow(ReadResource(resource));

    private static string ReadResource(string name)
    {
        using var stream = Source.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The resource {name} is missing from {Source.GetName().Name}.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
