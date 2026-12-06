using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Keeps the viewer offline: nothing in it may be able to reach the network, so a change that would is caught here.</summary>
public sealed partial class OfflineGuardTests
{
    private const char FirstDriveLetter = 'a';
    private const int DriveLetterCount = 26;
    private const string SelfSource = "'self'";
    private const string NoneSource = "'none'";

    private static readonly string[] ApplicationAssemblies = ["cMdViewer", "cMdViewer.Core", "cMdViewer.Editor"];

    private static readonly string[] NetworkAssemblies =
    [
        "System.Net.Http",
        "System.Net.Http.Json",
        "System.Net.Sockets",
        "System.Net.WebSockets",
        "System.Net.WebSockets.Client",
        "System.Net.Requests",
        "System.Net.WebClient",
        "System.Net.HttpListener",
        "System.Net.Mail",
        "System.Net.Ping",
        "System.Net.NameResolution",
        "System.Net.Security",
        "System.Net.ServicePoint",
        "System.Net.WebProxy",
    ];

    private static IReadOnlyList<string> LocalHosts() =>
        Enumerable.Range(FirstDriveLetter, DriveLetterCount)
            .Select(letter => $"https://{DocumentVirtualHost.DriveHostName((char)letter)}")
            .Append($"https://{DocumentVirtualHost.UncHostName}")
            .ToList();

    private static Dictionary<string, string[]> PagePolicy()
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Web", "viewer.html"));
        var policy = PolicyPattern().Match(html).Groups["policy"].Value;
        Assert.NotEmpty(policy);
        return policy
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(directive => directive.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(parts => parts[0], parts => parts[1..]);
    }

    private static IEnumerable<string> ReferencedAssemblies(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new PEReader(stream);
        var metadata = reader.GetMetadataReader();
        return metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name)).ToList();
    }

    [Fact]
    public void ThePage_LoadsPicturesAndMediaOnlyFromItselfAndTheLocalDriveHosts()
    {
        var policy = PagePolicy();

        Assert.Equal([SelfSource, "data:", "blob:", .. LocalHosts()], policy["img-src"]);
        Assert.Equal(LocalHosts(), policy["media-src"]);
    }

    [Fact]
    public void ThePage_AllowsNothingElseToLoad_AndNoScriptToTalkToTheNetwork()
    {
        var policy = PagePolicy();

        Assert.Equal([NoneSource], policy["default-src"]);
        Assert.Equal([SelfSource], policy["connect-src"]);
        Assert.Equal([SelfSource, "data:"], policy["font-src"]);
        Assert.Equal([NoneSource], policy["form-action"]);
        Assert.DoesNotContain("frame-src", policy.Keys);
        Assert.DoesNotContain("child-src", policy.Keys);
        Assert.DoesNotContain("worker-src", policy.Keys);
        Assert.All(policy["script-src"], source => Assert.StartsWith("'", source));
    }

    [Fact]
    public void ThePage_NamesNoWholeSchemeAndNoWildcardHost()
    {
        foreach (var (directive, sources) in PagePolicy())
        {
            Assert.DoesNotContain(sources, source => source is "http:" or "https:" or "ws:" or "wss:" or "*");
            Assert.True(sources.All(source => !source.Contains('*')), $"{directive} names a wildcard host.");
            Assert.True(
                sources.All(source => !source.StartsWith("http", StringComparison.Ordinal) || source.EndsWith(".local", StringComparison.Ordinal)),
                $"{directive} names a host that is not local.");
        }
    }

    [Fact]
    public void TheApplicationAndTheLibrariesItShips_ReferenceNoNetworkAssembly()
    {
        var pending = new Queue<string>(ApplicationAssemblies);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        while (pending.TryDequeue(out var name))
        {
            // The .NET and Windows assemblies live in the shared runtime, so only what ships beside the program is read.
            var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            if (!seen.Add(name) || !File.Exists(path))
            {
                continue;
            }

            foreach (var reference in ReferencedAssemblies(path))
            {
                if (NetworkAssemblies.Contains(reference, StringComparer.OrdinalIgnoreCase))
                {
                    found.Add($"{name} uses {reference}");
                }

                pending.Enqueue(reference);
            }
        }

        Assert.Empty(found);
        Assert.All(ApplicationAssemblies, name => Assert.Contains(name, seen));
    }

    [Fact]
    public void TheBrowser_StartsWithNoBackgroundTrafficAndKeepsItsCrashReportsToItself()
    {
        var options = MarkdownSurfaceOfflineOptions.Create();

        Assert.True(options.IsCustomCrashReportingEnabled);
        Assert.False(options.EnableTrackingPrevention);
        Assert.False(options.AllowSingleSignOnUsingOSPrimaryAccount);
        Assert.False(options.AreBrowserExtensionsEnabled);
        foreach (var switchName in new[] { "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-domain-reliability", "--no-pings", "msSmartScreenProtection" })
        {
            Assert.Contains(switchName, options.AdditionalBrowserArguments);
        }
    }

    [Theory]
    [InlineData("![clip](https://www.youtube.com/watch?v=abc123)")]
    [InlineData("![clip](https://youtu.be/abc123)")]
    [InlineData("![clip](https://vimeo.com/123456)")]
    public void ALinkToAVideoSite_IsNeverTurnedIntoAnEmbeddedPlayer(string markdown)
    {
        var html = string.Concat(new MarkdownDocumentRenderer().Render(markdown, CancellationToken.None).Select(section => section.Html));

        Assert.DoesNotContain("<iframe", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ALocalVideoFile_StillGetsAPlayer()
    {
        var html = string.Concat(new MarkdownDocumentRenderer().Render("![clip](clip.mp4)", CancellationToken.None).Select(section => section.Html));

        Assert.Contains("<video", html, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("""http-equiv="Content-Security-Policy"\s+content="(?<policy>[^"]*)""")]
    private static partial Regex PolicyPattern();
}
