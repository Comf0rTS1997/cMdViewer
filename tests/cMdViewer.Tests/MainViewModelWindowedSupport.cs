using System.Text;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

/// <summary>A synthetic document of many small chunks, with duplicate heading titles and a term that is spread unevenly over them.</summary>
internal static class WindowedViewModelDocument
{
    public const int TargetChunkChars = 600;
    public const int HardChunkChars = 3000;
    public const int ThresholdChars = 20_000;
    public const int LiveBudgetChars = 10_000;
    public const int SectionCount = 100;
    public const int SmallSectionCount = 8;
    public const string Term = "zebra";

    // Every third section mentions the term twice more, so the matches are neither one per chunk nor evenly spread.
    private const int RareSectionEvery = 3;

    private const string Filler = "Plain words that fill a paragraph out so that a few sections make up one chunk of the document, and a zebra grazes in the first of them.";

    public static readonly TimeSpan NoDebounce = TimeSpan.Zero;

    public static MarkdownDocumentRenderer CreateRenderer() => new(TargetChunkChars, HardChunkChars);

    public static MainWindowedLoadPolicy Policy(TimeSpan debounce) => new(ThresholdChars, LiveBudgetChars, debounce);

    public static string Build(int sections)
    {
        var builder = new StringBuilder();
        for (var section = 0; section < sections; section++)
        {
            builder.Append($"## Section {section}\n\n{Filler} Section {section}.\n\n### Notes\n\n");
            builder.Append(section % RareSectionEvery == 0 ? $"Notes of section {section}: a Zebra crossing, and another ZEBRA.\n\n" : $"Notes of section {section}.\n\n");
        }

        return builder.ToString();
    }

    public static int CountOccurrences(string text, string term)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(term, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += term.Length;
        }

        return count;
    }
}

/// <summary>What the full render and a fully indexed windowed document say about a text, to compare the view model's answers with.</summary>
internal sealed class WindowedViewModelReference
{
    private readonly MarkdownWindowedDocument document;

    private WindowedViewModelReference(MarkdownWindowedDocument document, IReadOnlyList<MarkdownHeading> headings, IReadOnlyList<string> chunkHtml, string fullHtml)
    {
        this.document = document;
        Headings = headings;
        ChunkHtml = chunkHtml;
        FullHtml = fullHtml;
    }

    public IReadOnlyList<MarkdownHeading> Headings { get; }

    public IReadOnlyList<string> ChunkHtml { get; }

    /// <summary>What the full render gives for the whole text, which the chunks must add up to.</summary>
    public string FullHtml { get; }

    public int ChunkCount => document.ChunkCount;

    public static async Task<WindowedViewModelReference> CreateAsync(string text)
    {
        var renderer = WindowedViewModelDocument.CreateRenderer();
        var sections = renderer.Render(text, CancellationToken.None).ToList();
        var headings = sections.SelectMany(section => section.Headings).ToList();
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        await using (var pass = document.StartIndexPass(CancellationToken.None))
        {
            await foreach (var unused in pass)
            {
            }
        }

        var html = new List<string>();
        for (var index = 0; index < document.ChunkCount; index++)
        {
            html.Add((await document.RenderChunkAsync(index, CancellationToken.None)).Html);
        }

        return new WindowedViewModelReference(document, headings, html, string.Concat(sections.Select(section => section.Html)));
    }

    public int ChunkOf(string headingId)
    {
        Assert.True(document.TryFindChunk(headingId, out var chunk), $"The reference does not know #{headingId}.");
        return chunk;
    }

    public Task<MarkdownWindowedSearchResult> SearchAsync(string term) => document.SearchAsync(term, CancellationToken.None);
}

/// <summary>Renders like the real renderer and keeps only weak references to the windowed documents it opened.</summary>
internal sealed class TrackingWindowedRenderer(IMarkdownDocumentRenderer inner, LifetimeTracker opened) : IMarkdownDocumentRenderer
{
    public IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken) => inner.Render(markdown, cancellationToken);

    public MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken)
    {
        var document = inner.OpenWindowed(markdown, cancellationToken);
        opened.Track(document);
        return document;
    }
}

/// <summary>A harness over the real WPF dispatcher, so continuations run on one thread the way they do in the app; build it on that thread.</summary>
internal sealed class WindowedViewModelHarness : IDisposable
{
    public WindowedViewModelHarness(MainWindowedLoadPolicy policy)
        : this(policy, WindowedViewModelDocument.CreateRenderer())
    {
    }

    public WindowedViewModelHarness(MainWindowedLoadPolicy policy, IMarkdownDocumentRenderer renderer)
    {
        Harness = new MainViewModelHarness(new AppSettings(), new UiDispatcher(), renderer, policy);
    }

    public MainViewModelHarness Harness { get; }

    public MainViewModel ViewModel => Harness.ViewModel;

    public FakeMarkdownSurface Surface => Harness.Surface;

    public string WriteDocument(string name, int sections) => Harness.WriteFile(name, WindowedViewModelDocument.Build(sections));

    /// <summary>Opens the text and waits until the background index is complete, so the outline and find have everything.</summary>
    public async Task<string> OpenAndIndexAsync(string text)
    {
        var path = Harness.WriteFile("big.md", text);
        await ViewModel.OpenPathAsync(path);
        await WindowedViewModelWaits.WaitUntilAsync(() => !ViewModel.IsIndexing && ViewModel.IndexProgress == 1.0);
        return path;
    }

    public void Dispose() => Harness.Dispose();
}

/// <summary>Polls for a state with a generous limit, so no test depends on how quickly a busy machine gets to it.</summary>
internal static class WindowedViewModelWaits
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the view model.");
            await Task.Delay(PollInterval);
        }
    }
}
