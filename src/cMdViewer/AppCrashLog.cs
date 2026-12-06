using System.IO;

namespace cMdViewer;

/// <summary>Appends crash reports to a text log that drops its oldest reports once it outgrows its cap.</summary>
public static class AppCrashLog
{
    private const char LineBreak = '\n';
    private const char EntryStart = '[';

    /// <summary>Each entry must start with "[" on a new line; the newest entry is always kept whole, even alone above the cap.</summary>
    public static void Append(string logPath, string entry, int maxCharacters)
    {
        var existing = File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;
        var combined = existing + entry;
        if (combined.Length > maxCharacters)
        {
            combined = DropOldestEntries(combined, entry, maxCharacters);
        }

        File.WriteAllText(logPath, combined);
    }

    // The cut moves forward to the next entry start, so no kept report is missing its first lines.
    private static string DropOldestEntries(string combined, string entry, int maxCharacters)
    {
        var searchFrom = Math.Max(combined.Length - maxCharacters, 0);
        var cut = combined.IndexOf($"{LineBreak}{EntryStart}", searchFrom, StringComparison.Ordinal);
        var newestStart = combined.Length - entry.Length;
        return cut < 0 || cut + 1 > newestStart ? entry : combined[(cut + 1)..];
    }
}
