using System.IO;

namespace cMdViewer.ViewModels;

/// <summary>Decides which local link targets the viewer may look up on disk.</summary>
public static class MainLinkTargets
{
    private const string NetworkPathPrefix = @"\\";

    /// <summary>A network target is only looked up on the share the current document came from, so a link cannot make Windows contact another server.</summary>
    public static bool MayProbe(string targetPath, string? currentDocumentPath)
    {
        var target = Normalize(targetPath);
        if (!IsNetworkPath(target))
        {
            return true;
        }

        if (currentDocumentPath is null)
        {
            return false;
        }

        var current = Normalize(currentDocumentPath);
        return IsNetworkPath(current) && string.Equals(Path.GetPathRoot(target), Path.GetPathRoot(current), StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path) => path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    // Device paths such as \\?\UNC\server\share start the same way and count as network paths too.
    private static bool IsNetworkPath(string path) => path.StartsWith(NetworkPathPrefix, StringComparison.Ordinal);
}
