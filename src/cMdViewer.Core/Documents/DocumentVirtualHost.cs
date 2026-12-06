using System.Text.RegularExpressions;

namespace cMdViewer.Core.Documents;

/// <summary>Maps a local document to the virtual host name the web view uses to load its relative images.</summary>
public sealed partial record DocumentVirtualHost(string HostName, string RootFolder, string BaseUrl)
{
    internal const string UncHostName = "doc-unc.local";

    public static string DriveHostName(char driveLetter) => $"drive-{char.ToLowerInvariant(driveLetter)}.local";

    public static DocumentVirtualHost For(string documentPath)
    {
        var fullPath = Path.GetFullPath(documentPath);
        var directory = Path.GetDirectoryName(fullPath) ?? throw new ArgumentException("Path has no directory.", nameof(documentPath));
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;

        // A share is mapped at its root like a drive, so relative links may climb above the document's folder.
        var host = DriveRootPattern().IsMatch(root) ? DriveHostName(root[0]) : UncHostName;
        var segments = directory[root.Length..]
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);
        var path = string.Concat(segments.Select(segment => segment + "/"));
        return new DocumentVirtualHost(host, root, $"https://{host}/{path}");
    }

    [GeneratedRegex(@"^[A-Za-z]:\\$")]
    private static partial Regex DriveRootPattern();
}
