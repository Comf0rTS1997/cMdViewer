using System.Globalization;
using System.Text;
using System.Text.Json;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Synthetic chunk HTML for the windowed page: headings with predictable ids between paragraphs that wrap to several lines.</summary>
internal static class WindowedTestChunks
{
    public const int ChunkCount = 40;

    // Source characters the page is told each chunk has; the HTML below is bigger than this, so the page's first estimate is off.
    public const int ChunkChars = 80_000;

    public const int PartsPerChunk = 200;

    private const string Filler = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat. Duis aute irure dolor in reprehenderit in voluptate velit esse cillum dolore.";

    /// <summary>Five paragraphs and a code line with six "zebra" and three "zebra crossing" in all, spread over inline tags, a line break and a block boundary.</summary>
    public const string ZebraBlock =
        "<p>The zebra crossing near the zoo, and a ZEBRA again.</p>"
        + "<p>Split ze<b>br</b>a across inline tags.</p>"
        + "<p>A zebra\n   crossing with a line break in the source.</p>"
        + "<p>Ends with zebra</p><p>crossing starts the next block.</p>"
        + "<pre><code>zebra in code</code></pre>";

    public const int ZebraMatches = 6;
    public const int ZebraCrossingMatches = 3;

    // Far enough below the top of the chunk to start outside the first screen.
    public const int ZebraAfterPart = 20;

    public static string HeadingId(int chunk, int part) => $"c{chunk}-p{part}";

    /// <summary>A chunk that holds the zebra block, so every find test knows how many matches it has.</summary>
    public static string FindableHtml(int chunk) => HtmlWithBlockAfter(chunk, ZebraAfterPart, ZebraBlock);

    public static string Html(int chunk) => Html(chunk, PartsPerChunk, string.Empty);

    /// <summary>The same chunk with extra markup at its start, such as a link or a block the page must enhance.</summary>
    public static string Html(int chunk, int parts, string prefix)
    {
        var builder = new StringBuilder(prefix);
        for (var part = 0; part < parts; part++)
        {
            AppendPart(builder, chunk, part);
        }

        return builder.ToString();
    }

    /// <summary>A chunk with a block of markup after the given part, far enough down to start outside the first screen.</summary>
    public static string HtmlWithBlockAfter(int chunk, int part, string block)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < PartsPerChunk; index++)
        {
            AppendPart(builder, chunk, index);
            if (index == part)
            {
                builder.Append(block);
            }
        }

        return builder.ToString();
    }

    private static void AppendPart(StringBuilder builder, int chunk, int part) =>
        builder.Append(CultureInfo.InvariantCulture, $"<h2 id=\"{HeadingId(chunk, part)}\">Chunk {chunk} part {part}</h2><p>Chunk {chunk} part {part}: {Filler}</p>");

    public static WindowedDocumentLayout Layout(int count, int budgetChunks) => Layout(count, budgetChunks, null, null);

    public static WindowedDocumentLayout Layout(int count, int budgetChunks, int? anchorChunk, string? anchorId) =>
        new([.. Enumerable.Repeat(ChunkChars, count)], budgetChunks * ChunkChars, anchorChunk, anchorId);
}

/// <summary>Answers the page's chunk requests with synthetic chunks, and can withhold replies to play a slow host.</summary>
internal sealed class WindowedChunkServer : IDisposable
{
    private readonly MarkdownSurface surface;
    private readonly List<(int Generation, int Index)> withheld = [];
    private readonly List<IReadOnlyList<int>> batches = [];

    public WindowedChunkServer(MarkdownSurface surface)
    {
        this.surface = surface;
        surface.ChunksRequested += OnChunksRequested;
    }

    /// <summary>Withholds every reply until released.</summary>
    public bool HoldAll { get; set; }

    /// <summary>Indexes whose replies are withheld until released.</summary>
    public HashSet<int> Held { get; } = [];

    public Func<int, string> Render { get; set; } = WindowedTestChunks.Html;

    public IReadOnlyList<IReadOnlyList<int>> Batches => batches;

    /// <summary>The generation each request batch carried.</summary>
    public List<int> Generations { get; } = [];

    public IReadOnlyList<int> Requested => [.. batches.SelectMany(batch => batch)];

    public IReadOnlyList<int> Withheld => [.. withheld.Select(entry => entry.Index)];

    public void Release(Func<int, bool> match)
    {
        var due = withheld.Where(entry => match(entry.Index)).ToList();
        withheld.RemoveAll(due.Contains);
        foreach (var (generation, index) in due)
        {
            surface.ShowChunk(generation, index, Render(index));
        }
    }

    public void ReleaseAll() => Release(_ => true);

    public void Dispose() => surface.ChunksRequested -= OnChunksRequested;

    private void OnChunksRequested(object? sender, ChunkRequest request)
    {
        batches.Add(request.Indexes);
        Generations.Add(request.Generation);
        foreach (var index in request.Indexes)
        {
            if (HoldAll || Held.Contains(index))
            {
                withheld.Add((request.Generation, index));
            }
            else
            {
                surface.ShowChunk(request.Generation, index, Render(index));
            }
        }
    }
}

/// <summary>Page scripts for the windowed document; each returns JSON-serializable facts about the live DOM.</summary>
internal static class MarkdownSurfaceWindowedScripts
{
    public const string WindowReadyMessageType = "windowReady";
    public const string ChunksRequestedMessageType = "chunksRequested";
    public const string ChunksReleasedMessageType = "chunksReleased";
    public const string AnchorMissingMessageType = "anchorMissing";

    public const string ChunkFacts = """
        (() => {
            const chunks = [...document.querySelectorAll('#doc > .chunk[data-chunk]')];
            const doc = getComputedStyle(document.getElementById('doc'));
            return {
                count: chunks.length,
                loaded: chunks.filter(chunk => chunk.childElementCount > 0).map(chunk => Number(chunk.dataset.chunk)),
                heights: chunks.map(chunk => chunk.getBoundingClientRect().height),
                styleHeights: chunks.map(chunk => chunk.style.height),
                documentHeight: document.documentElement.scrollHeight,
                padding: parseFloat(doc.paddingTop) + parseFloat(doc.paddingBottom),
                scrollY,
                windowed: document.documentElement.classList.contains('windowed'),
                anchoring: getComputedStyle(document.documentElement).overflowAnchor,
            };
        })()
        """;

    public const string ChunkTops = """
        (() => ({ tops: [...document.querySelectorAll('#doc > .chunk[data-chunk]')].map(chunk => chunk.getBoundingClientRect().top + scrollY) }))()
        """;

    /// <summary>The text of every range painted by the named highlight, in the order the page added them.</summary>
    public static string HighlightTexts(string name) => $"[...(CSS.highlights.get('{name}') ?? [])].map(range => range.toString())";

    public static string HighlightCount(string name) => $"(CSS.highlights.get('{name}')?.size ?? 0)";

    /// <summary>Lets a few frames pass, which is how long the page keeps re-aiming at a target after a jump.</summary>
    public const string WatchFrames = """
        (() => {
            window.__framesWatched = false;
            let remaining = 10;
            const step = () => (--remaining > 0 ? requestAnimationFrame(step) : (window.__framesWatched = true));
            requestAnimationFrame(step);
            return true;
        })()
        """;

    public const string FramesWatched = "window.__framesWatched === true";

    /// <summary>Lets the page finish re-aiming at the target it just opened on, so a jump the test makes next is not undone by it.</summary>
    public static async Task SettleAsync(MarkdownSurfaceTestHost host)
    {
        await host.EvaluateAsync(WatchFrames);
        await host.WaitUntilAsync(FramesWatched, "the page to settle");
    }

    public const string ActiveMatchPainted ="(CSS.highlights.get('find-active')?.size ?? 0) === 1";

    public const string AllHighlight = "find-all";
    public const string ActiveHighlight = "find-active";

    /// <summary>Where the active match is on screen, and how much of the window is left above the find box.</summary>
    public const string ActiveMatchPlace = """
        (() => {
            const range = [...(CSS.highlights.get('find-active') ?? [])][0];
            if (!range) {
                return null;
            }

            const rect = range.getBoundingClientRect();
            const inset = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--bottom-inset')) || 0;
            return { top: rect.top, bottom: rect.bottom, available: innerHeight - inset, text: range.toString() };
        })()
        """;

    /// <summary>Counts how many times the style of the placeholder is rewritten, which is how often the page resizes it.</summary>
    public static string CountStyleWrites(int chunk) => $$"""
        (() => {
            window.__styleWrites = 0;
            const chunk = document.querySelector('#doc > .chunk[data-chunk="{{chunk}}"]');
            new MutationObserver(records => { window.__styleWrites += records.length; }).observe(chunk, { attributes: true, attributeFilter: ['style'] });
            return true;
        })()
        """;

    public const string StyleWrites = "window.__styleWrites";

    public const string AtEndOfDocument ="Math.abs(scrollY + innerHeight - document.documentElement.scrollHeight) < 2";

    public const string LoadedChunks ="[...document.querySelectorAll('#doc > .chunk[data-chunk]')].filter(chunk => chunk.childElementCount > 0).map(chunk => Number(chunk.dataset.chunk))";

    public static string LoadedChunksAre(IEnumerable<int> expected) =>
        $"JSON.stringify({LoadedChunks}) === {JsonSerializer.Serialize(JsonSerializer.Serialize(expected))}";

    public static string ChunkIsLoaded(int chunk) =>
        $"(document.querySelector('#doc > .chunk[data-chunk=\"{chunk}\"]')?.childElementCount ?? 0) > 0";

    public static string TopOf(string id) => $"document.getElementById({JsonSerializer.Serialize(id)})?.getBoundingClientRect().top ?? null";

    /// <summary>Scrolls so that the viewport starts the given distance below the top of the chunk, clear of its edges.</summary>
    public static string ScrollIntoChunk(int chunk, double inside) =>
        $"(() => {{ const chunk = document.querySelector('#doc > .chunk[data-chunk=\"{chunk}\"]'); scrollTo(0, chunk.getBoundingClientRect().top + scrollY + {inside.ToString(CultureInfo.InvariantCulture)}); return scrollY; }})()";

    /// <summary>Scrolls so that the element rests the given distance below the top of the viewport.</summary>
    public static string ScrollIdTo(string id, double offset) =>
        $"(() => {{ scrollBy(0, document.getElementById({JsonSerializer.Serialize(id)}).getBoundingClientRect().top - {offset.ToString(CultureInfo.InvariantCulture)}); return scrollY; }})()";

    /// <summary>Stretches the block after the heading, as a diagram or image would when it finishes loading.</summary>
    public static string GrowBlockAfter(string id, int height) =>
        $"(() => {{ document.getElementById({JsonSerializer.Serialize(id)}).nextElementSibling.style.height = '{height}px'; return true; }})()";

    /// <summary>Keeps a weak reference to the element, so a test can see whether the page still holds it.</summary>
    public static string TrackWeakly(string id) =>
        $"(() => {{ window.__tracked = new WeakRef(document.getElementById({JsonSerializer.Serialize(id)})); return true; }})()";

    public const string TrackedIsCollected = "window.__tracked.deref() === undefined";

    public static string ChunkHeight(int chunk) =>
        $"document.querySelector('#doc > .chunk[data-chunk=\"{chunk}\"]').getBoundingClientRect().height";

    /// <summary>True once the chunk is laid out and the page has taken its real height as the one it keeps for it, which the page does a frame after the layout.</summary>
    public static string ChunkIsMeasured(int chunk) => $$"""
        (() => {
            const section = document.querySelector('#doc > .chunk[data-chunk="{{chunk}}"]');
            const content = section?.firstElementChild;
            return content != null
                && content.checkVisibility({ contentVisibilityAuto: true })
                && Math.abs(parseFloat(section.style.containIntrinsicBlockSize) - section.getBoundingClientRect().height) < 0.5;
        })()
        """;

    public static string Click(string href) =>
        $"(() => {{ const link = document.querySelector('#doc a[href=' + JSON.stringify({JsonSerializer.Serialize(href)}) + ']'); if (!link) {{ return false; }} link.click(); return true; }})()";
}
