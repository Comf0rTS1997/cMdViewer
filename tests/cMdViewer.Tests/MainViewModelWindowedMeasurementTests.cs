using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using cMdViewer.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace cMdViewer.Tests;

/// <summary>Opt-in measurements of the real view model and page on a document of about 100 MB; they write a report to the file named by the environment variable and do nothing without it.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MainViewModelWindowedMeasurementTests : IDisposable
{
    private const string OutputVariable = "CMDVIEWER_WINDOWED_VM_MEASURE_OUTPUT";
    private const string DocumentFileName = "measured.md";
    private const long TargetDocumentChars = 100L * 1024 * 1024;
    private const int RealisticUnitChars = 1400;
    private const int DenseUnitChars = 436;
    private const double MegabyteBytes = 1024 * 1024;
    private const int SteadySamples = 3;
    private const string FirstHeadingId = "section-v-u0";
    private const double StallReportMilliseconds = 60;
    private const string WarmUpFileName = "warm-up.md";
    private const string WarmUpMarkdown = "# Warm up\n\nA page that is up before the measurement starts.\n";
    private const string WarmUpShown = "document.querySelector('#doc h1')?.textContent === 'Warm up'";
    private const string RareTerm = "zzrareword";
    private const string CommonTerm = "the";
    private const string VeryCommonTerm = "e";
    private const string CollectGarbageMethod = "HeapProfiler.collectGarbage";
    private const string EmptyParameters = "{}";

    private const string FirstChunkVisible = """
        (() => {
            const heading = document.querySelector('#doc > .chunk[data-chunk="0"] h2');
            return heading !== null && heading.getBoundingClientRect().top < innerHeight;
        })()
        """;

    private static readonly TimeSpan MeasureTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SamplePause = TimeSpan.FromMilliseconds(20);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedVmMeasure").FullName;

    public MainViewModelWindowedMeasurementTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task Measure_OpeningSearchingAndJumping_InADocumentOf100Megabytes() => wpf.RunAsync(async () =>
    {
        var output = Environment.GetEnvironmentVariable(OutputVariable);
        if (string.IsNullOrEmpty(output))
        {
            return;
        }

        var report = new StringBuilder();
        try
        {
            await MeasureAsync(report, "realistic headings (one per about 1.4K characters)", RealisticUnitChars);
            await MeasureAsync(report, "dense headings (one per about 440 characters)", DenseUnitChars);
        }
        catch (Exception exception)
        {
            report.AppendLine(exception.ToString());
            throw;
        }
        finally
        {
            File.WriteAllText(output, report.ToString());
        }
    });

    private async Task MeasureAsync(StringBuilder report, string label, int unitChars)
    {
        report.AppendLine(CultureInfo.InvariantCulture, $"=== {label}");
        var scenario = Path.Combine(folder, $"unit-{unitChars}");
        Directory.CreateDirectory(scenario);
        var document = WriteDocument(Path.Combine(scenario, DocumentFileName), unitChars);
        report.AppendLine(CultureInfo.InvariantCulture, $"document {document.Chars / MegabyteBytes:0.0} M chars, {document.Headings} headings, last heading {document.LastHeadingId}");
        var baseline = ManagedMegabytes();
        var policy = MainWindowedLoadPolicy.Default with { FindDebounce = TimeSpan.Zero };
        await using var session = await WindowedWebSession.StartAsync(scenario, policy);

        // The tab's page is up before the clock starts, so what is measured is the open, not the start of the browser.
        var warmUp = Path.Combine(scenario, WarmUpFileName);
        File.WriteAllText(warmUp, WarmUpMarkdown);
        await session.ViewModel.OpenPathAsync(warmUp).WaitAsync(MeasureTimeout);
        await session.WaitForScriptAsync(WarmUpShown, "the warm-up page", MeasureTimeout);
        await Task.Delay(Settle);
        var opened = Stopwatch.StartNew();
        var probe = new LatencyProbe(ProbeInterval, opened);
        var timeline = new Timeline(session.ViewModel, opened, document.Headings);

        var gcAtStart = GcSnapshot.Take();
        probe.Start();
        await session.ViewModel.OpenPathAsync(document.Path).WaitAsync(MeasureTimeout);
        var openReturned = opened.Elapsed;
        await session.WaitForScriptAsync(FirstChunkVisible, "the first chunk on screen", MeasureTimeout);
        var firstChunkVisible = opened.Elapsed;
        var gcAtFirstChunk = GcSnapshot.Take();
        await session.WaitUntilAsync(() => timeline.IndexDoneAt is not null && timeline.OutlineDoneAt is not null, "the index pass and the whole outline", MeasureTimeout);
        var indexDone = timeline.IndexDoneAt!.Value;
        var outlineDone = timeline.OutlineDoneAt!.Value;
        var gcAtEnd = GcSnapshot.Take();
        await probe.StopAsync();

        report.AppendLine(CultureInfo.InvariantCulture, $"open returned (page ready) after {openReturned.TotalMilliseconds:0} ms, first chunk visible after {firstChunkVisible.TotalMilliseconds:0} ms");
        report.AppendLine(CultureInfo.InvariantCulture, $"index pass done after {indexDone.TotalMilliseconds:0} ms, outline complete ({document.Headings} items) after {outlineDone.TotalMilliseconds:0} ms");
        report.AppendLine(probe.Summarize("UI latency from open to the full outline", TimeSpan.Zero, outlineDone));
        report.AppendLine($"turns over 60 ms late (start time, lateness): {probe.Stalls(StallReportMilliseconds)}");
        report.AppendLine($"dispatcher operations over 40 ms (start, duration, priority, delegate): {probe.SlowOperations(0)}");
        report.AppendLine(probe.Summarize("UI latency while the index pass ran", firstChunkVisible, indexDone));
        report.AppendLine($"garbage collections before the first chunk: {gcAtFirstChunk.Since(gcAtStart)}; from the first chunk to the full outline: {gcAtEnd.Since(gcAtFirstChunk)}");
        report.AppendLine(CultureInfo.InvariantCulture, $"index progress notifications {timeline.ProgressNotifications}, outline change notifications {timeline.OutlineChanges}");
        report.AppendLine(CultureInfo.InvariantCulture, $"host managed memory after the index completes: {ManagedMegabytes() - baseline:0} MB above the baseline before opening (text string alone {document.Chars * 2 / MegabyteBytes:0} MB)");

        await AppendMemoryAsync(report, session, "first screen");
        await MeasureFindAsync(report, session, RareTerm);
        await MeasureFindAsync(report, session, CommonTerm);
        await MeasureFindAsync(report, session, VeryCommonTerm);
        session.ViewModel.IsFindOpen = false;
        await MeasureJumpAsync(report, session, document.LastHeadingId);
        await AppendMemoryAsync(report, session, "at the last heading");
        await MeasureJumpAsync(report, session, document.FirstHeadingId);
        await AppendMemoryAsync(report, session, "back at the first heading");
        Assert.Null(session.ViewModel.ErrorMessage);
    }

    private static async Task MeasureFindAsync(StringBuilder report, WindowedWebSession session, string term)
    {
        var viewModel = session.ViewModel;
        viewModel.IsFindOpen = true;
        viewModel.FindText = string.Empty;
        var shown = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.FindStatus) && viewModel.FindStatus.Length > 0 && !viewModel.FindStatus.StartsWith("Indexing", StringComparison.Ordinal))
            {
                shown.TrySetResult(viewModel.FindStatus);
            }
        }

        viewModel.PropertyChanged += OnChanged;
        var watch = Stopwatch.StartNew();
        viewModel.FindText = term;
        var status = await shown.Task.WaitAsync(MeasureTimeout);
        var statusTime = watch.Elapsed;
        viewModel.PropertyChanged -= OnChanged;

        // The first match is in the first chunk for common terms and in the last chunk for the rare one, which the page has to load.
        await session.WaitUntilAsync(async () => (await session.EvaluateAsync(MarkdownSurfaceWindowedScripts.ActiveMatchPlace)).ValueKind == JsonValueKind.Object, "the active match painted", MeasureTimeout);
        var painted = watch.Elapsed;
        report.AppendLine(CultureInfo.InvariantCulture, $"find \"{term}\": status \"{status}\" after {statusTime.TotalMilliseconds:0} ms, first match painted in the page after {painted.TotalMilliseconds:0} ms");
        viewModel.FindText = string.Empty;
    }

    private static string HeadingOnScreen(string id) =>
        $"(() => {{ const rect = document.getElementById({JsonSerializer.Serialize(id)})?.getBoundingClientRect(); return rect !== undefined && rect.top >= 0 && rect.bottom <= innerHeight; }})()";

    private static async Task MeasureJumpAsync(StringBuilder report, WindowedWebSession session, string id)
    {
        var item = session.ViewModel.Outline.Single(candidate => candidate.Id == id);
        var watch = Stopwatch.StartNew();
        session.ViewModel.SelectedHeading = item;
        var steady = 0;
        TimeSpan? reached = null;
        var deadline = DateTime.UtcNow + MeasureTimeout;
        while (steady < SteadySamples)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Never reached #{id}.");
            // The last heading of a document cannot reach the top of the window, so being fully on screen is what counts.
            var aligned = (await session.EvaluateAsync(HeadingOnScreen(id))).GetBoolean();
            steady = aligned ? steady + 1 : 0;
            if (aligned)
            {
                reached ??= watch.Elapsed;
            }
            else
            {
                reached = null;
            }

            await Task.Delay(SamplePause);
        }

        report.AppendLine(CultureInfo.InvariantCulture, $"jump to #{id}: heading on screen and holding still after {reached!.Value.TotalMilliseconds:0} ms (sampled every {SamplePause.TotalMilliseconds:0} ms plus the script round trip)");
    }

    private static async Task AppendMemoryAsync(StringBuilder report, WindowedWebSession session, string label)
    {
        await CollectGarbageAsync(session);
        await Task.Delay(Settle);
        await CollectGarbageAsync(session);
        var core = session.Core;
        var infos = await core.Environment.GetProcessExtendedInfosAsync();
        var renderer = infos.Single(info => info.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && info.AssociatedFrameInfos.Any(frame => frame.FrameId == core.FrameId));
        using var process = Process.GetProcessById(renderer.ProcessInfo.ProcessId);
        process.Refresh();
        var all = infos.Select(info => Process.GetProcessById(info.ProcessInfo.ProcessId)).ToList();
        var total = all.Sum(each =>
        {
            each.Refresh();
            return each.PrivateMemorySize64;
        });
        report.AppendLine(CultureInfo.InvariantCulture, $"memory {label}: tab renderer private {process.PrivateMemorySize64 / MegabyteBytes:0} MB, working set {process.WorkingSet64 / MegabyteBytes:0} MB, peak working set {process.PeakWorkingSet64 / MegabyteBytes:0} MB, all webview processes private {total / MegabyteBytes:0} MB");
        foreach (var each in all)
        {
            each.Dispose();
        }
    }

    private static Task CollectGarbageAsync(WindowedWebSession session) =>
        session.Core.CallDevToolsProtocolMethodAsync(CollectGarbageMethod, EmptyParameters);

    private static double ManagedMegabytes()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(true) / MegabyteBytes;
    }

    /// <summary>Streams a document of the given size to disk, so the writer never holds it whole.</summary>
    private static MeasuredDocument WriteDocument(string path, int unitChars)
    {
        long chars = 0;
        var headings = 0;
        var first = FirstHeadingId;
        var last = string.Empty;
        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            var unit = new StringBuilder();
            while (chars < TargetDocumentChars)
            {
                unit.Clear();
                AppendUnit(unit, headings, unitChars);
                writer.Write(unit);
                chars += unit.Length;
                last = $"section-v-u{headings}";
                headings++;
            }

            unit.Clear();
            unit.Append(CultureInfo.InvariantCulture, $"## Closing {headings}\n\nThe end of the document holds one {RareTerm} and nothing more.\n");
            writer.Write(unit);
            chars += unit.Length;
            headings++;
            last = $"closing-{headings - 1}";
        }

        return new MeasuredDocument(path, chars, headings, first, last);
    }

    // A unit is a heading, prose with inline markup, and for the larger one a list, code and a table, like a long technical document.
    private static void AppendUnit(StringBuilder builder, int index, int unitChars)
    {
        var tag = $"v-u{index}";
        builder.Append(CultureInfo.InvariantCulture, $"## Section {tag}\n\n");
        builder.Append(CultureInfo.InvariantCulture, $"The **{tag}** section describes a component with `inline code`, a [link](https://example.com/{tag}) and enough prose to wrap over several lines in the reading column, so that the layout is realistic. Another sentence follows with *emphasis* and more words to make the paragraph long enough.\n\n");
        if (unitChars < RealisticUnitChars)
        {
            return;
        }

        builder.Append("- first item of the list with a few words\n- second item of the list with a few more words\n- third item with `code` inside\n\n");
        builder.Append("```csharp\npublic sealed class Sample\n{\n    public int Add(int left, int right)\n    {\n        return left + right;\n    }\n}\n```\n\n");
        builder.Append("| Name | Value | Notes |\n|:-----|------:|:------|\n| alpha | 1 | first row |\n| beta | 2 | second row |\n\n");
    }

    /// <summary>Collection counts and the time the process spent paused for them, which shows up as UI turns coming late.</summary>
    private readonly record struct GcSnapshot(int Gen0, int Gen1, int Gen2, TimeSpan Paused)
    {
        public static GcSnapshot Take() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration());

        public string Since(GcSnapshot earlier) => string.Create(
            CultureInfo.InvariantCulture,
            $"gen0 {Gen0 - earlier.Gen0}, gen1 {Gen1 - earlier.Gen1}, gen2 {Gen2 - earlier.Gen2}, paused {(Paused - earlier.Paused).TotalMilliseconds:0} ms");
    }

    private sealed record SlowOperation(double AtMilliseconds, double Milliseconds, string Priority, string Target)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{AtMilliseconds:0} ms {Milliseconds:0} ms {Priority} {Target}");
    }

    private sealed record MeasuredDocument(string Path, long Chars, int Headings, string FirstHeadingId, string LastHeadingId);

    /// <summary>Notes when the index pass ends and the outline is complete, and counts the notifications the dispatcher has to work through for them.</summary>
    private sealed class Timeline
    {
        private bool wasIndexing;

        public Timeline(MainViewModel viewModel, Stopwatch clock, int headings)
        {
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.IndexProgress))
                {
                    ProgressNotifications++;
                }

                if (e.PropertyName != nameof(MainViewModel.IsIndexing))
                {
                    return;
                }

                if (viewModel.IsIndexing)
                {
                    wasIndexing = true;
                }
                else if (wasIndexing)
                {
                    IndexDoneAt ??= clock.Elapsed;
                }
            };
            viewModel.Outline.CollectionChanged += (_, _) =>
            {
                OutlineChanges++;
                if (viewModel.Outline.Count == headings)
                {
                    OutlineDoneAt ??= clock.Elapsed;
                }
            };
        }

        public int ProgressNotifications { get; private set; }

        public int OutlineChanges { get; private set; }

        public TimeSpan? IndexDoneAt { get; private set; }

        public TimeSpan? OutlineDoneAt { get; private set; }
    }

    /// <summary>A timer on the UI thread at input priority, so how late its ticks come is how long the UI thread was away; it never touches the thread pool the host's work saturates.</summary>
    private sealed class LatencyProbe
    {
        private const double SlowOperationMilliseconds = 40;

        private readonly List<(double AtMilliseconds, double LateMilliseconds)> samples = [];
        private readonly List<SlowOperation> slowOperations = [];
        private readonly Stopwatch clock;
        private readonly TimeSpan interval;
        private readonly DispatcherTimer timer;
        private TimeSpan lastTick;
        private TimeSpan operationStarted;

        public LatencyProbe(TimeSpan interval, Stopwatch clock)
        {
            this.interval = interval;
            this.clock = clock;
            timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = interval };
            timer.Tick += OnTick;
        }

        public void Start()
        {
            lastTick = clock.Elapsed;
            timer.Start();
            timer.Dispatcher.Hooks.OperationStarted += OnOperationStarted;
            timer.Dispatcher.Hooks.OperationCompleted += OnOperationCompleted;
        }

        public Task StopAsync()
        {
            timer.Stop();
            timer.Dispatcher.Hooks.OperationStarted -= OnOperationStarted;
            timer.Dispatcher.Hooks.OperationCompleted -= OnOperationCompleted;
            return Task.CompletedTask;
        }

        /// <summary>The dispatcher operations that ran longer than the given time, with where each came from, which names what held the UI thread.</summary>
        public string SlowOperations(double overMilliseconds) =>
            string.Join("; ", slowOperations.Where(operation => operation.Milliseconds > overMilliseconds));

        private void OnOperationStarted(object? sender, DispatcherHookEventArgs e) => operationStarted = clock.Elapsed;

        private void OnOperationCompleted(object? sender, DispatcherHookEventArgs e)
        {
            var took = clock.Elapsed - operationStarted;
            if (took.TotalMilliseconds < SlowOperationMilliseconds)
            {
                return;
            }

            var method = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e.Operation) as Delegate;
            var target = method is null ? "?" : $"{method.Method.DeclaringType?.Name}.{method.Method.Name}";
            slowOperations.Add(new SlowOperation(operationStarted.TotalMilliseconds, took.TotalMilliseconds, e.Operation.Priority.ToString(), target));
        }

        /// <summary>When the ticks that came more than the given time late started, so a stall can be matched to what the host was doing then.</summary>
        public string Stalls(double overMilliseconds) =>
            string.Join(", ", samples.Where(sample => sample.LateMilliseconds > overMilliseconds).Select(sample => string.Create(CultureInfo.InvariantCulture, $"{sample.AtMilliseconds:0} ms +{sample.LateMilliseconds:0}")));

        public string Summarize(string label, TimeSpan from, TimeSpan to)
        {
            var late = samples.Where(sample => sample.AtMilliseconds >= from.TotalMilliseconds && sample.AtMilliseconds <= to.TotalMilliseconds).Select(sample => sample.LateMilliseconds).Order().ToArray();
            if (late.Length == 0)
            {
                return $"{label}: no samples";
            }

            double Percentile(double fraction) => late[Math.Min(late.Length - 1, (int)(late.Length * fraction))];
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{label}: {late.Length} ticks of a {interval.TotalMilliseconds:0} ms timer, lateness p50 {Percentile(0.5):0.0} ms, p95 {Percentile(0.95):0.0} ms, p99 {Percentile(0.99):0.0} ms, max {late[^1]:0.0} ms, over 50 ms {late.Count(value => value > 50)}, over 100 ms {late.Count(value => value > 100)}");
        }

        private void OnTick(object? sender, EventArgs e)
        {
            var now = clock.Elapsed;
            samples.Add((lastTick.TotalMilliseconds, (now - lastTick - interval).TotalMilliseconds));
            lastTick = now;
        }
    }
}
