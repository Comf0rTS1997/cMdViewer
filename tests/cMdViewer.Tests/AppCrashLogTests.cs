namespace cMdViewer.Tests;

public sealed class AppCrashLogTests : IDisposable
{
    private const int Cap = 400;
    private const int EntryCount = 12;
    private const int OversizedEntryLength = 1000;

    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerCrashLog").FullName;
    private readonly string logPath;

    public AppCrashLogTests()
    {
        logPath = Path.Combine(folder, "crash.log");
    }

    public void Dispose()
    {
        Directory.Delete(folder, true);
    }

    [Fact]
    public void Append_BelowTheCap_KeepsEveryEntry()
    {
        AppCrashLog.Append(logPath, Entry(1), Cap);
        AppCrashLog.Append(logPath, Entry(2), Cap);

        Assert.Equal(Entry(1) + Entry(2), File.ReadAllText(logPath));
    }

    [Fact]
    public void Append_OverTheCap_DropsTheOldestEntriesWhole()
    {
        for (var index = 0; index < EntryCount; index++)
        {
            AppCrashLog.Append(logPath, Entry(index), Cap);
        }

        var text = File.ReadAllText(logPath);
        Assert.True(text.Length <= Cap, $"The log holds {text.Length} characters.");
        Assert.StartsWith("[", text);
        Assert.EndsWith(Entry(EntryCount - 1), text);
        Assert.DoesNotContain(Entry(0), text);
    }

    [Fact]
    public void Append_AnEntryLargerThanTheCap_KeepsJustThatEntry()
    {
        AppCrashLog.Append(logPath, Entry(1), Cap);
        var oversized = $"[2026-10-15 12:00:00 +00:00] Startup{Environment.NewLine}{new string('x', OversizedEntryLength)}{Environment.NewLine}{Environment.NewLine}";

        AppCrashLog.Append(logPath, oversized, Cap);

        Assert.Equal(oversized, File.ReadAllText(logPath));
    }

    private static string Entry(int index) =>
        $"[2026-10-15 12:00:{index:00} +00:00] Startup{Environment.NewLine}System.InvalidOperationException: failure {index}{Environment.NewLine}   at Somewhere(){Environment.NewLine}{Environment.NewLine}";
}
