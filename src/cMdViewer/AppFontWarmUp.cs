using System.Diagnostics;
using System.IO;
using cMdViewer.Services;

namespace cMdViewer;

/// <summary>The startup font scan is best effort; Settings scans again on demand when it failed here.</summary>
public static class AppFontWarmUp
{
    public static async Task RunAsync(IFontCatalog fonts)
    {
        try
        {
            await fonts.WarmUpAsync();
        }
        catch (Exception exception) when (exception is FileFormatException or IOException or UnauthorizedAccessException)
        {
            // These are what WPF throws for a corrupt, locked or unreadable installed font, which must not end the app.
            Trace.TraceWarning($"Warming up the font lists failed: {exception.Message}");
        }
    }
}
