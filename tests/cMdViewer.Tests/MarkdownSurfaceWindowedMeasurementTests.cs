using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;
using Microsoft.Web.WebView2.Core;

namespace cMdViewer.Tests;

/// <summary>Opt-in measurements of a 100 MB-equivalent windowed document; they write a table to the file named by the environment variable and do nothing without it.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceWindowedMeasurementTests : IDisposable
{
    private const string OutputVariable = "CMDVIEWER_WINDOWED_MEASURE_OUTPUT";
    private const int ChunkCount = 400;
    private const int ChunkChars = 256 * 1024;
    private const int BudgetChunks = 200;
    private const int Variants = 8;
    private const int UnitChars = 1400;
    private const int FarChunk = ChunkCount - 1;
    private const double InsideChunk = 1000;
    private const int FramesPerRun = 120;
    private const double ScrollStep = 400;
    private const double ChunkJump = 60000;
    private const double MegabyteBytes = 1024 * 1024;
    private const string CollectGarbageMethod = "HeapProfiler.collectGarbage";
    private const string HeapUsageMethod = "Runtime.getHeapUsage";
    private const string DomCountersMethod = "Memory.getDOMCounters";
    private const string EmptyParameters = "{}";
    private const string DocumentFileName = "measured.md";
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerWindowedMeasure").FullName;

    public MarkdownSurfaceWindowedMeasurementTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose()
    {
        Assert.Empty(wpf.TakeUnhandledExceptions());
        Directory.Delete(folder, true);
    }

    [Fact]
    public Task Measure_MemoryTimingAndFrames_OfA100MegabyteDocument() => wpf.RunAsync(async () =>
    {
        var output = Environment.GetEnvironmentVariable(OutputVariable);
        if (string.IsNullOrEmpty(output))
        {
            return;
        }

        var report = new StringBuilder();
        try
        {
            await MeasureAsync(report);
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

    private static async Task AckAsync(MarkdownSurfaceTestHost host)
    {
        var before = host.AnchorMisses.Count;
        host.Surface.ScrollToHeading("__ack__");
        await host.WaitUntilAsync(() => host.AnchorMisses.Count > before, "the page to answer in turn");
    }

    private async Task MeasureAsync(StringBuilder report)
    {
        var variants = Enumerable.Range(0, Variants).Select(RenderVariant).ToArray();
        report.AppendLine(CultureInfo.InvariantCulture, $"chunk source chars {ChunkChars}, chunk html bytes {variants.Average(html => html.Length):0}");
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        using var server = new WindowedChunkServer(host.Surface) { HoldAll = true, Render = index => variants[index % Variants] };
        var layout = new WindowedDocumentLayout([.. Enumerable.Repeat(ChunkChars, ChunkCount)], BudgetChunks * ChunkChars, null, null);
        var path = Path.Combine(folder, DocumentFileName);

        var begin = host.BeginWindowedAsync(path, false, layout);
        await host.WaitUntilAsync(() => server.Batches.Count > 0, "the first request");
        await host.EvaluateAsync(InstallMarks);
        await AppendMemoryAsync(report, host, "400 placeholders, nothing loaded");
        report.AppendLine(await FramesAsync(host, "scrolling 120 frames of 400 px over placeholders", 0, ScrollStep));

        // The host stays silent from here on and the chunks are pushed one by one, so each phase loads exactly what it should.
        var posted = new Dictionary<int, double>();
        var generation = host.Surface.CurrentGeneration;
        posted[0] = EpochMilliseconds();
        server.Release(index => index == 0);
        await begin.WaitAsync(MarkdownSurfaceTestHost.LoadTimeout);
        await Task.Delay(Settle);
        await AppendMemoryAsync(report, host, "1 chunk loaded (chunk 0)");
        report.AppendLine(await TimingsAsync(host, posted, new[] { 0 }));
        report.AppendLine(await FramesAsync(host, "scrolling 120 frames of 400 px inside loaded content", 0, ScrollStep));
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(0, 0));

        await PushAsync(host, generation, variants, posted, Enumerable.Range(1, BudgetChunks - 1));
        await Task.Delay(Settle);
        await AppendMemoryAsync(report, host, "budget full at the start (chunks 0-199)");
        report.AppendLine(await TimingsAsync(host, posted, new[] { 1, 2, 3, 100, 199 }));
        report.AppendLine(await FramesAsync(host, "scrolling 120 frames of 400 px through a loaded chunk", 50, ScrollStep));
        report.AppendLine(await FramesAsync(host, "jumping 120 frames of 60000 px across loaded chunks", 40, ChunkJump));

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(FarChunk, InsideChunk));
        await PushAsync(host, generation, variants, posted, Enumerable.Range(ChunkCount - BudgetChunks, BudgetChunks).Reverse());
        await Task.Delay(Settle);
        await AppendMemoryAsync(report, host, "scrolled to the end, budget full there (chunks 200-399)");

        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk(0, InsideChunk));
        await PushAsync(host, generation, variants, posted, Enumerable.Range(0, BudgetChunks));
        await Task.Delay(Settle);
        await AppendMemoryAsync(report, host, "scrolled back, budget full at the start again");
        var loaded = (await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.LoadedChunks)).EnumerateArray().Count();
        report.AppendLine(CultureInfo.InvariantCulture, $"loaded chunks in the DOM at the end {loaded}, released messages {host.ChunkReleases.Sum(release => release.Indexes.Count)}");
    }

    private static double EpochMilliseconds() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;

    private static async Task PushAsync(MarkdownSurfaceTestHost host, int generation, string[] variants, Dictionary<int, double> posted, IEnumerable<int> indexes)
    {
        var count = 0;
        foreach (var index in indexes)
        {
            posted[index] = EpochMilliseconds();
            host.Surface.ShowChunk(generation, index, variants[index % Variants]);

            // Waiting for every tenth chunk keeps the page's message queue short without hiding the cost of each insertion.
            if (++count % 10 == 0)
            {
                await AckAsync(host);
            }
        }

        await AckAsync(host);
    }

    private static string RenderVariant(int variant)
    {
        var builder = new StringBuilder();
        var unit = 0;
        while (builder.Length < ChunkChars)
        {
            AppendUnit(builder, variant, unit++);
        }

        var markdown = builder.ToString();
        return string.Concat(new MarkdownDocumentRenderer().Render(markdown, CancellationToken.None).Select(section => section.Html));
    }

    // One unit is about 1.4K characters of what a long technical document holds: a heading, prose, a list, code and a table.
    private static void AppendUnit(StringBuilder builder, int variant, int unit)
    {
        var tag = $"v{variant}-u{unit}";
        builder.Append(CultureInfo.InvariantCulture, $"## Section {tag}\n\n");
        builder.Append(CultureInfo.InvariantCulture, $"The **{tag}** section describes a component with `inline code`, a [link](https://example.com/{tag}) and enough prose to wrap over several lines in the reading column, so that the layout is realistic. Another sentence follows with *emphasis* and more words to make the paragraph long enough.\n\n");
        builder.Append("- first item of the list with a few words\n- second item of the list with a few more words\n- third item with `code` inside\n\n");
        builder.Append("```csharp\npublic sealed class Sample\n{\n    public int Add(int left, int right)\n    {\n        return left + right;\n    }\n}\n```\n\n");
        builder.Append("| Name | Value | Notes |\n|:-----|------:|:------|\n| alpha | 1 | first row |\n| beta | 2 | second row |\n\n");
    }

    private async Task AppendMemoryAsync(StringBuilder report, MarkdownSurfaceTestHost host, string label)
    {
        await CollectGarbageAsync(host);
        await Task.Delay(Settle);
        await CollectGarbageAsync(host);
        var core = host.WebView.CoreWebView2;
        var infos = await core.Environment.GetProcessExtendedInfosAsync();
        var renderer = infos.Single(info => info.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && info.AssociatedFrameInfos.Any(frame => frame.FrameId == core.FrameId));
        using var process = Process.GetProcessById(renderer.ProcessInfo.ProcessId);
        process.Refresh();
        var heap = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync(HeapUsageMethod, EmptyParameters)).RootElement;
        var counters = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync(DomCountersMethod, EmptyParameters)).RootElement;
        var all = infos.Select(info => Process.GetProcessById(info.ProcessInfo.ProcessId)).ToList();
        var total = all.Sum(each => { each.Refresh(); return each.PrivateMemorySize64; });
        report.AppendLine(CultureInfo.InvariantCulture, $"{label}: renderer private {process.PrivateMemorySize64 / MegabyteBytes:0} MB, working set {process.WorkingSet64 / MegabyteBytes:0} MB, peak working set {process.PeakWorkingSet64 / MegabyteBytes:0} MB, all webview processes private {total / MegabyteBytes:0} MB, js heap {heap.GetProperty("usedSize").GetDouble() / MegabyteBytes:0} MB, dom nodes {counters.GetProperty("nodes").GetInt32()}");
        foreach (var each in all)
        {
            each.Dispose();
        }
    }

    private static Task CollectGarbageAsync(MarkdownSurfaceTestHost host) =>
        host.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(CollectGarbageMethod, EmptyParameters);

    private static async Task<string> TimingsAsync(MarkdownSurfaceTestHost host, Dictionary<int, double> posted, IEnumerable<int> chunks)
    {
        var marks = await host.EvaluateAsync("window.__marks");
        var lines = chunks.Select(chunk => marks.TryGetProperty(chunk.ToString(CultureInfo.InvariantCulture), out var mark)
            ? string.Create(CultureInfo.InvariantCulture, $"chunk {chunk}: in the DOM {mark.GetProperty("inserted").GetDouble() - posted[chunk]:0} ms after the post, visible {mark.GetProperty("frame").GetDouble() - posted[chunk]:0} ms after")
            : $"chunk {chunk}: no mark");
        return string.Join("; ", lines);
    }

    private static async Task<string> FramesAsync(MarkdownSurfaceTestHost host, string label, double startChunk, double step)
    {
        await host.EvaluateAsync(MarkdownSurfaceWindowedScripts.ScrollIntoChunk((int)startChunk, InsideChunk));
        await host.EvaluateAsync(string.Create(CultureInfo.InvariantCulture, $"(() => {{ window.__frames = null; const deltas = []; let last = null; const step = now => {{ if (last !== null) {{ deltas.push(now - last); }} last = now; if (deltas.length < {FramesPerRun}) {{ scrollBy(0, {step}); requestAnimationFrame(step); }} else {{ deltas.sort((a, b) => a - b); window.__frames = {{ mean: deltas.reduce((a, b) => a + b, 0) / deltas.length, p95: deltas[Math.floor(deltas.length * 0.95)], max: deltas[deltas.length - 1], slow: deltas.filter(d => d > 33.4).length }}; }} }}; requestAnimationFrame(step); return true; }})()"));
        await host.WaitUntilAsync("window.__frames !== null && window.__frames !== undefined", "the frame sampling");
        var frames = await host.EvaluateAsync("window.__frames");
        return string.Create(CultureInfo.InvariantCulture, $"{label}: mean frame {frames.GetProperty("mean").GetDouble():0.0} ms, p95 {frames.GetProperty("p95").GetDouble():0.0} ms, max {frames.GetProperty("max").GetDouble():0.0} ms, frames over 33 ms {frames.GetProperty("slow").GetInt32()} of {FramesPerRun}");
    }

    private const string InstallMarks = """
        (() => {
            window.__marks = {};
            new MutationObserver(records => {
                for (const record of records) {
                    const index = record.target.dataset?.chunk;
                    if (index !== undefined && record.addedNodes.length > 0) {
                        const inserted = performance.timeOrigin + performance.now();
                        requestAnimationFrame(() => requestAnimationFrame(() => { window.__marks[index] = { inserted, frame: performance.timeOrigin + performance.now() }; }));
                    }
                }
            }).observe(document.getElementById('doc'), { childList: true, subtree: true });
            return true;
        })()
        """;
}
