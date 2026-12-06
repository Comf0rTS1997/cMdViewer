using System.Diagnostics;
using cMdViewer.Services;

namespace cMdViewer.Tests;

public sealed class AppFontWarmUpTests
{
    private const string BrokenFontMessage = "The installed font file Broken.ttf is corrupt.";

    [Fact]
    public async Task RunAsync_WhenAFontIsBroken_LogsAWarningAndCarriesOn()
    {
        var catalog = new ThrowingFontCatalog(new FileFormatException(BrokenFontMessage));
        using var log = new AppFontWarmUpTraceRecorder();
        Trace.Listeners.Add(log);
        try
        {
            await AppFontWarmUp.RunAsync(catalog);
        }
        finally
        {
            Trace.Listeners.Remove(log);
        }

        Assert.Equal(1, catalog.WarmUpCount);
        Assert.Contains(log.Messages, message => message.Contains(BrokenFontMessage, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_AnyOtherFailure_StillEndsUpWithTheCaller()
    {
        var catalog = new ThrowingFontCatalog(new InvalidOperationException("A bug, not a font problem."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => AppFontWarmUp.RunAsync(catalog));
    }

    private sealed class ThrowingFontCatalog(Exception failure) : IFontCatalog
    {
        public int WarmUpCount { get; private set; }

        public IReadOnlyList<string> BodyFonts => [];

        public IReadOnlyList<string> MonospaceFonts => [];

        public Task WarmUpAsync()
        {
            WarmUpCount++;
            return Task.FromException(failure);
        }
    }

    /// <summary>Keeps every trace line written while it is listening; other tests may write too, so callers look for their own line.</summary>
    private sealed class AppFontWarmUpTraceRecorder : TraceListener
    {
        private readonly Lock gate = new();
        private readonly List<string> messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (gate)
                {
                    return messages.ToArray();
                }
            }
        }

        public override void Write(string? message) => Record(message);

        public override void WriteLine(string? message) => Record(message);

        private void Record(string? message)
        {
            lock (gate)
            {
                messages.Add(message ?? string.Empty);
            }
        }
    }
}
