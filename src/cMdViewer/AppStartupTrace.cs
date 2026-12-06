using System.Diagnostics;
#if STARTUP_TRACE
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
#endif

namespace cMdViewer;

/// <summary>Startup timeline whose implementation is compiled in only with STARTUP_TRACE; static because it records before the service provider exists.</summary>
public static class AppStartupTrace
{
    // Folds the stage names to empty in a normal build so their text never reaches the assembly.
#if STARTUP_TRACE
    private const bool IsCompiledIn = true;
#else
    private const bool IsCompiledIn = false;
#endif

    // Stage names end up in logs compared across runs, so they stay stable.
    public const string MainEntered = IsCompiledIn ? "main" : "";
    public const string AppConstructed = IsCompiledIn ? "app-ctor" : "";
    public const string Startup = IsCompiledIn ? "on-startup" : "";
    public const string Primary = IsCompiledIn ? "primary" : "";
    public const string Forwarding = IsCompiledIn ? "forwarding" : "";
    public const string Forwarded = IsCompiledIn ? "forwarded" : "";
    public const string ForwardFailed = IsCompiledIn ? "forward-failed" : "";
    public const string ProviderBuilt = IsCompiledIn ? "provider-built" : "";
    public const string BrowserWarmUp = IsCompiledIn ? "browser-warm-up" : "";
    public const string EnvironmentReady = IsCompiledIn ? "environment-ready" : "";
    public const string SpareStarted = IsCompiledIn ? "spare-started" : "";
    public const string SpareReady = IsCompiledIn ? "spare-ready" : "";
    public const string SpareReleased = IsCompiledIn ? "spare-released" : "";
    public const string SpareFailed = IsCompiledIn ? "spare-failed" : "";
    public const string RendererWarmed = IsCompiledIn ? "renderer-warmed" : "";
    public const string SettingsLoaded = IsCompiledIn ? "settings-loaded" : "";
    public const string ThemeStarted = IsCompiledIn ? "theme-started" : "";
    public const string AssociationsSynced = IsCompiledIn ? "associations-synced" : "";
    public const string WindowsStarting = IsCompiledIn ? "windows-start" : "";
    public const string DocumentsShown = IsCompiledIn ? "documents-shown" : "";
    public const string FontsWarmed = IsCompiledIn ? "fonts-warmed" : "";
    public const string Exiting = IsCompiledIn ? "exit" : "";
    public const string ForwardReceived = IsCompiledIn ? "forward-received" : "";
    public const string ForwardOpening = IsCompiledIn ? "forward-open" : "";
    public const string ForwardShown = IsCompiledIn ? "forward-shown" : "";
    public const string WindowCreating = IsCompiledIn ? "window-create" : "";
    public const string WindowConstructed = IsCompiledIn ? "window-constructed" : "";
    public const string WindowShown = IsCompiledIn ? "window-shown" : "";
    public const string WindowRendered = IsCompiledIn ? "window-rendered" : "";
    public const string TabReselected = IsCompiledIn ? "tab-reselected" : "";
    public const string TabCreated = IsCompiledIn ? "tab-created" : "";
    public const string ViewConnected = IsCompiledIn ? "view-connected" : "";
    public const string ViewLoaded = IsCompiledIn ? "view-loaded" : "";
    public const string AttachBegin = IsCompiledIn ? "attach-begin" : "";
    public const string DrivesScanned = IsCompiledIn ? "drives-scanned" : "";
    public const string EnvironmentCreated = IsCompiledIn ? "environment-created" : "";
    public const string CoreReady = IsCompiledIn ? "core-ready" : "";
    public const string DrivesMapped = IsCompiledIn ? "drives-mapped" : "";
    public const string NavigateCalled = IsCompiledIn ? "navigate-called" : "";
    public const string PageReady = IsCompiledIn ? "page-ready" : "";
    public const string OpenBegin = IsCompiledIn ? "open-begin" : "";
    public const string ReadDone = IsCompiledIn ? "read-done" : "";
    public const string ShowBegin = IsCompiledIn ? "show-begin" : "";
    public const string FirstSectionProduced = IsCompiledIn ? "first-section-produced" : "";
    public const string PageReload = IsCompiledIn ? "page-reload" : "";
    public const string BeginPosted = IsCompiledIn ? "begin-posted" : "";
    public const string FirstSectionPosted = IsCompiledIn ? "first-section-posted" : "";
    public const string FirstSectionAcked = IsCompiledIn ? "first-section-acked" : "";
    public const string EndPosted = IsCompiledIn ? "end-posted" : "";
    public const string Rendered = IsCompiledIn ? "rendered" : "";
    public const string WindowedOpened = IsCompiledIn ? "windowed-opened" : "";
    public const string FirstChunkPosted = IsCompiledIn ? "first-chunk-posted" : "";
    public const string IndexPassDone = IsCompiledIn ? "index-pass-done" : "";

    public const string BytesDetail = IsCompiledIn ? "bytes" : "";
    public const string PathLengthDetail = IsCompiledIn ? "path-length" : "";
    public const string FilesDetail = IsCompiledIn ? "files" : "";

    private const string BuildConstant = "STARTUP_TRACE";

#if STARTUP_TRACE
    private const string LogFileName = "startup-trace.log";
    private const string HeaderFormat = "=== started {0:yyyy-MM-dd HH:mm:ss.fff zzz}  pid {1}  {2}  files {3}";
    private const string MarkFormat = "{0} {1,9:F1} ms  tid {2,-3} {3,-4} {4}";
    private const string DetailFormat = "{0}={1}";
    private const string UndecidedRole = "undecided";
    private const string NoOwner = "-";
    private const string WindowPrefix = "w";
    private const string TabPrefix = "t";
    private const char DetailSeparator = ' ';

    private static readonly string LogPath = Path.Combine(AppComposition.DataDirectory, LogFileName);
    private static readonly int ProcessId = Environment.ProcessId;
    private static readonly long ClockStart = Stopwatch.GetTimestamp();
    private static readonly DateTimeOffset ProcessStart = ReadProcessStart();
    private static readonly TimeSpan StartupLead = MeasureStartupLead();
    private static readonly Lock Gate = new();
    private static readonly Lock WriteGate = new();
    private static readonly List<TraceMark> Pending = [];
    private static readonly OwnerIds WindowIds = new(WindowPrefix);
    private static readonly OwnerIds TabIds = new(TabPrefix);

    private static string role = UndecidedRole;
    private static int fileCount;
    private static bool isHeaderWritten;

    [Conditional(BuildConstant)]
    public static void Mark(string stage)
    {
        Record(stage, NoOwner, null);
    }

    [Conditional(BuildConstant)]
    public static void Mark(string stage, string detailName, long detailValue)
    {
        Record(stage, NoOwner, FormatDetail(detailName, detailValue));
    }

    [Conditional(BuildConstant)]
    public static void MarkWindow(string stage, object window)
    {
        Record(stage, WindowIds.IdOf(window), null);
    }

    /// <summary>Tab-side callers pass the tab's reading surface, the one object they all reach, as the tab key.</summary>
    [Conditional(BuildConstant)]
    public static void MarkTab(string stage, object tab)
    {
        Record(stage, TabIds.IdOf(tab), null);
    }

    [Conditional(BuildConstant)]
    public static void MarkTab(string stage, object tab, string detailName, long detailValue)
    {
        Record(stage, TabIds.IdOf(tab), FormatDetail(detailName, detailValue));
    }

    /// <summary>Records only the first time the tab reaches the stage, so a per-section stage stays one line.</summary>
    [Conditional(BuildConstant)]
    public static void MarkTabOnce(string stage, object tab)
    {
        if (!TabIds.TryReachFirst(tab, stage))
        {
            return;
        }

        Record(stage, TabIds.IdOf(tab), null);
    }

    /// <summary>Records when the task finishes, on the thread that finished it, without awaiting it.</summary>
    [Conditional(BuildConstant)]
    public static void MarkTabOnCompletion(Task task, string stage, object tab)
    {
        _ = task.ContinueWith(_ => MarkTab(stage, tab), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    [Conditional(BuildConstant)]
    public static void MarkPrimary(int commandLineFileCount) => MarkRole(Primary, commandLineFileCount);

    [Conditional(BuildConstant)]
    public static void MarkForwarding(int commandLineFileCount) => MarkRole(Forwarding, commandLineFileCount);

    /// <summary>Appends the buffered marks to the log; callers flush once the screen has settled, so the disk never delays startup.</summary>
    [Conditional(BuildConstant)]
    public static void Flush()
    {
        // The write gate keeps blocks in order while Mark only ever waits for the short buffer swap.
        lock (WriteGate)
        {
            var text = DrainPending();
            if (text.Length == 0)
            {
                return;
            }

            Append(text);
        }
    }

    private static void MarkRole(string runRole, int commandLineFileCount)
    {
        lock (Gate)
        {
            role = runRole;
            fileCount = commandLineFileCount;
        }

        Record(runRole, NoOwner, FormatDetail(FilesDetail, commandLineFileCount));
    }

    private static void Record(string stage, string owner, string? detail)
    {
        var mark = new TraceMark(StartupLead + Stopwatch.GetElapsedTime(ClockStart), Environment.CurrentManagedThreadId, stage, owner, detail);
        lock (Gate)
        {
            Pending.Add(mark);
        }
    }

    private static string DrainPending()
    {
        TraceMark[] marks;
        string? header = null;
        lock (Gate)
        {
            marks = [.. Pending];
            Pending.Clear();
            if (!isHeaderWritten && marks.Length > 0)
            {
                isHeaderWritten = true;
                header = string.Format(CultureInfo.InvariantCulture, HeaderFormat, ProcessStart, ProcessId, role, fileCount);
            }
        }

        var builder = new StringBuilder();
        if (header is not null)
        {
            builder.AppendLine(header);
        }

        foreach (var mark in marks)
        {
            builder.AppendLine(FormatMark(mark));
        }

        return builder.ToString();
    }

    private static string FormatMark(TraceMark mark)
    {
        var label = mark.Detail is null ? mark.Stage : string.Join(DetailSeparator, mark.Stage, mark.Detail);
        return string.Format(CultureInfo.InvariantCulture, MarkFormat, ProcessId, mark.Elapsed.TotalMilliseconds, mark.ThreadId, mark.Owner, label);
    }

    private static string FormatDetail(string name, long value) => string.Format(CultureInfo.InvariantCulture, DetailFormat, name, value);

    private static void Append(string text)
    {
        try
        {
            File.AppendAllText(LogPath, text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must never end the app, so a lost block is only reported.
            Trace.TraceWarning($"Writing the startup trace {LogPath} failed: {exception.Message}");
        }
    }

    private static DateTimeOffset ReadProcessStart()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime);
    }

    // The process start time is coarse wall-clock time, so it only anchors the precise stopwatch once.
    private static TimeSpan MeasureStartupLead() => DateTimeOffset.Now - ProcessStart - Stopwatch.GetElapsedTime(ClockStart);

    private readonly record struct TraceMark(TimeSpan Elapsed, int ThreadId, string Stage, string Owner, string? Detail);

    /// <summary>Short ids in first-seen order; weak keys let closed tabs and windows be collected.</summary>
    private sealed class OwnerIds(string prefix)
    {
        private readonly ConditionalWeakTable<object, string> ids = new();
        private readonly ConditionalWeakTable<object, HashSet<string>> reachedStages = new();
        private int count;

        public string IdOf(object owner)
        {
            lock (Gate)
            {
                if (!ids.TryGetValue(owner, out var id))
                {
                    id = string.Concat(prefix, (++count).ToString(CultureInfo.InvariantCulture));
                    ids.Add(owner, id);
                }

                return id;
            }
        }

        public bool TryReachFirst(object owner, string stage)
        {
            lock (Gate)
            {
                return reachedStages.GetOrCreateValue(owner).Add(stage);
            }
        }
    }
#else
    // Empty signatures keep the call sites compiling, so a normal build ships no trace code.
    [Conditional(BuildConstant)]
    public static void Mark(string stage)
    {
    }

    [Conditional(BuildConstant)]
    public static void Mark(string stage, string detailName, long detailValue)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkWindow(string stage, object window)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkTab(string stage, object tab)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkTab(string stage, object tab, string detailName, long detailValue)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkTabOnce(string stage, object tab)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkTabOnCompletion(Task task, string stage, object tab)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkPrimary(int commandLineFileCount)
    {
    }

    [Conditional(BuildConstant)]
    public static void MarkForwarding(int commandLineFileCount)
    {
    }

    [Conditional(BuildConstant)]
    public static void Flush()
    {
    }
#endif
}
