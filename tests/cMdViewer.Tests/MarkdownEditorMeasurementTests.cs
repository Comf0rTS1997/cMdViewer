using System.Diagnostics;
using System.Globalization;
using System.Text;
using cMdViewer.Core.Editing;
using cMdViewer.Editor;
using ICSharpCode.AvalonEdit;

namespace cMdViewer.Tests;

/// <summary>An opt-in measurement of the editor on a document of the largest size it edits; it writes a report to the file named by the environment variable and does nothing without it.</summary>
[Collection(WpfCollection.Name)]
public sealed class MarkdownEditorMeasurementTests
{
    private const string OutputVariable = "CMDVIEWER_EDITOR_MEASURE_OUTPUT";
    private const double MegabyteBytes = 1024 * 1024;
    private const int UnitChars = 80;
    private const int Edits = 1000;
    private const int Snapshots = 1000;

    private readonly WpfAppFixture wpf;

    public MarkdownEditorMeasurementTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    [Fact]
    public async Task MeasureTheEditorOnTheLargestEditableDocument()
    {
        var output = Environment.GetEnvironmentVariable(OutputVariable);
        if (string.IsNullOrEmpty(output))
        {
            return;
        }

        var text = BuildDocument(EditorLimits.MaxEditableChars);
        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"document {text.Length / MegabyteBytes:0.0} M chars");

        var lines = await wpf.Dispatcher.InvokeAsync(async () =>
        {
            var before = Collect();
            using var host = new MarkdownEditorHost();
            var loading = Stopwatch.StartNew();
            await host.LoadAsync(text, CancellationToken.None);
            report.AppendLine(CultureInfo.InvariantCulture, $"load {loading.ElapsedMilliseconds} ms, {host.LineCount:N0} lines");
            report.AppendLine(CultureInfo.InvariantCulture, $"memory after load, text still in hand: {(Collect() - before) / MegabyteBytes:0.0} MB");

            var document = ((TextEditor)host.View).Document;
            var edit = Stopwatch.StartNew();
            for (var index = 0; index < Edits; index++)
            {
                document.Insert(document.TextLength / 2, "x");
            }

            report.AppendLine(CultureInfo.InvariantCulture, $"{Edits} single-character edits in the middle: {edit.Elapsed.TotalMilliseconds / Edits * 1000:0.0} us each");

            var snapshotting = Stopwatch.StartNew();
            for (var index = 0; index < Snapshots; index++)
            {
                _ = host.CreateSnapshot();
            }

            report.AppendLine(CultureInfo.InvariantCulture, $"{Snapshots} snapshots: {snapshotting.Elapsed.TotalMilliseconds / Snapshots * 1000:0.0} us each");

            var materializing = Stopwatch.StartNew();
            var snapshot = host.CreateSnapshot();
            var copy = await Task.Run(snapshot.GetText);
            report.AppendLine(CultureInfo.InvariantCulture, $"snapshot to string on a worker: {materializing.ElapsedMilliseconds} ms ({copy.Length:N0} chars)");

            var replacing = Stopwatch.StartNew();
            host.ReplaceText(string.Concat(copy.AsSpan(0, copy.Length / 2), "CHANGED", copy.AsSpan(copy.Length / 2)));
            report.AppendLine(CultureInfo.InvariantCulture, $"replace text with one change in the middle: {replacing.ElapsedMilliseconds} ms");

            return host.LineCount;
        }).Task.Unwrap();

        report.AppendLine(CultureInfo.InvariantCulture, $"lines at the end {lines:N0}");
        await File.WriteAllTextAsync(output, report.ToString());
    }

    private static long Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(true);
    }

    private static string BuildDocument(int chars)
    {
        var builder = new StringBuilder(chars + UnitChars);
        var line = 0;
        while (builder.Length < chars)
        {
            builder.Append(line % 40 == 0 ? "## Heading " : "Some plain words of the document, with `code` and *emphasis*, line ").Append(line).Append('\n');
            line++;
        }

        return builder.ToString();
    }
}
