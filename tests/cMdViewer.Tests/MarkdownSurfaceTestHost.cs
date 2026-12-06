using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Interop;
using cMdViewer.Core.Rendering;
using cMdViewer.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace cMdViewer.Tests;

/// <summary>Hosts a WebView2 with the real MarkdownSurface attached in a window that is created but never shown, and records what the page reports.</summary>
internal sealed class MarkdownSurfaceTestHost : IAsyncDisposable
{
    public static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);

    private const string HostWindowName = "cMdViewer surface test";
    private const string UserDataFolderName = "WebView2";
    private const int HostWidth = 1024;
    private const int HostHeight = 768;
    private const int OffScreenPosition = -32000;

    // Popup without WS_VISIBLE, kept off the taskbar and never activated.
    private const int PopupStyle = unchecked((int)0x80000000);
    private const int ToolWindowExtendedStyle = 0x00000080;
    private const int NoActivateExtendedStyle = 0x08000000;

    private const string ConsoleEvent = "Runtime.consoleAPICalled";
    private const string ExceptionEvent = "Runtime.exceptionThrown";
    private const string LogEvent = "Log.entryAdded";
    private const string EnableRuntime = "Runtime.enable";
    private const string EnableLog = "Log.enable";
    private const string EmptyParameters = "{}";
    private const string ReadyMessageType = "ready";
    private const int SettledFrames = 10;
    private const double SettledTolerance = 0.5;

    // Installed before the page's own scripts, so every violation and uncaught error from the first byte on is kept.
    private const string ProbeScript = """
        (() => {
            const probe = { csp: [], errors: [] };
            Object.defineProperty(window, '__surfaceProbe', { value: probe });
            document.addEventListener('securitypolicyviolation', event => probe.csp.push(`${event.violatedDirective} ${event.blockedURI}`));
            window.addEventListener('error', event => probe.errors.push(String(event.message)));
            window.addEventListener('unhandledrejection', event => probe.errors.push(String(event.reason)));
        })();
        """;

    // Teardown took up to 20 seconds with just three hosts competing for the machine, so this only guards against a browser that never exits.
    private static readonly TimeSpan BrowserExitTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly string[] ProblemConsoleTypes = ["error", "warning", "assert"];
    private static readonly string[] ProblemLogLevels = ["error", "warning"];

    private readonly HwndSource hostWindow;
    private readonly MarkdownSurfaceEnvironment? ownedEnvironment;
    private readonly MarkdownDocumentRenderer renderer = new();
    private readonly List<Task> pendingSetup = [];

    /// <summary>Owns the environment when given one; otherwise shares one whose owner waits for its browser to exit.</summary>
    private MarkdownSurfaceTestHost(MarkdownSurface surface, MarkdownSurfaceEnvironment? ownedEnvironment)
    {
        this.ownedEnvironment = ownedEnvironment;
        WebView = new WebView2();

        // An unshown WPF Window never connects its content to a presentation source, so WebView2 would never build its child window.
        hostWindow = new HwndSource(new HwndSourceParameters(HostWindowName)
        {
            Width = HostWidth,
            Height = HostHeight,
            PositionX = OffScreenPosition,
            PositionY = OffScreenPosition,
            WindowStyle = PopupStyle,
            ExtendedWindowStyle = ToolWindowExtendedStyle | NoActivateExtendedStyle,
        })
        {
            RootVisual = new Border { Child = WebView },
        };

        Surface = surface;
        Surface.ZoomStepRequested += (_, step) => ZoomSteps.Add(step);
        Surface.ShortcutInvoked += (_, name) => Shortcuts.Add(name);
        Surface.LinkActivated += (_, href) => Links.Add(href);
        Surface.ScriptFailed += (_, message) => ScriptFailures.Add(message);
        Surface.ActiveHeadingChanged += (_, id) => ActiveHeadings.Add(id);
        Surface.FindStateChanged += (_, state) => FindStates.Add(state);
        Surface.FilesDropped += (_, paths) => DroppedFiles.Add(paths);
        Surface.ChunksReleased += (_, release) => ChunkReleases.Add(release);
        Surface.AnchorMissing += (_, request) => AnchorMisses.Add(request);
        Surface.ChunkFindCountReported += (_, count) => ChunkFindCounts.Add(count);
        WebView.CoreWebView2InitializationCompleted += OnCoreWebView2InitializationCompleted;
    }

    public MarkdownSurface Surface { get; }

    public WebView2 WebView { get; }

    public List<int> ZoomSteps { get; } = [];

    public List<string> Shortcuts { get; } = [];

    public List<string> Links { get; } = [];

    public List<string> ScriptFailures { get; } = [];

    public List<string?> ActiveHeadings { get; } = [];

    public List<FindState> FindStates { get; } = [];

    public List<IReadOnlyList<string>> DroppedFiles { get; } = [];

    public List<ChunkRelease> ChunkReleases { get; } = [];

    public List<AnchorRequest> AnchorMisses { get; } = [];

    public List<ChunkFindCount> ChunkFindCounts { get; } = [];

    public List<string> ConsoleProblems { get; } = [];

    /// <summary>The type of every message the page posted, including ones the surface ignores.</summary>
    public List<string> PageMessageTypes { get; } = [];

    public bool IsHostWindowVisible => IsWindowVisible(hostWindow.Handle);

    /// <summary>A host with its own environment and WebView2 profile under the folder; disposing it waits for its browser to exit.</summary>
    public static Task<MarkdownSurfaceTestHost> CreateAsync(string folder, SurfaceAppearance appearance)
    {
        var environment = new MarkdownSurfaceEnvironment(Path.Combine(folder, UserDataFolderName));
        return StartAsync(new MarkdownSurfaceTestHost(new MarkdownSurface(environment), environment), appearance);
    }

    /// <summary>A host on an environment the caller owns, which also leaves waiting for the browser to exit to the caller.</summary>
    public static Task<MarkdownSurfaceTestHost> CreateSharingAsync(MarkdownSurfaceEnvironment environment, SurfaceAppearance appearance) =>
        StartAsync(new MarkdownSurfaceTestHost(new MarkdownSurface(environment), null), appearance);

    /// <summary>A host for a surface built elsewhere, such as a tab's, whose owner sets its appearance and waits for its browser to exit.</summary>
    public static Task<MarkdownSurfaceTestHost> AttachAsync(MarkdownSurface surface) => StartAsync(new MarkdownSurfaceTestHost(surface, null), null);

    private static async Task<MarkdownSurfaceTestHost> StartAsync(MarkdownSurfaceTestHost host, SurfaceAppearance? appearance)
    {
        try
        {
            if (appearance is not null)
            {
                host.Surface.ApplyAppearance(appearance);
            }

            await host.Surface.AttachAsync(host.WebView).WaitAsync(LoadTimeout);
            await Task.WhenAll(host.pendingSetup).WaitAsync(LoadTimeout);

            // AttachAsync returns once navigation starts; scripts evaluated before the page's ready message would hit a page still loading.
            await host.WaitUntilAsync(() => host.PageMessageTypes.Contains(ReadyMessageType), "the viewer page to report ready");
            return host;
        }
        catch
        {
            // The half-built host still owns a window and possibly a browser process.
            await host.DisposeAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<MarkdownSection>> ShowAsync(string path)
    {
        var shown = new List<MarkdownSection>();
        await ShowAsync(path, shown.Add).WaitAsync(LoadTimeout);
        return shown;
    }

    /// <summary>Streams the file exactly as the view model does, without a cancellation token of its own.</summary>
    public Task ShowAsync(string path, Action<MarkdownSection> sectionShown) => StreamAsync(path, false, sectionShown);

    /// <summary>Begins a windowed document the way the view model does, without a cancellation token of its own; the caller serves its chunks.</summary>
    public Task BeginWindowedAsync(string path, bool keepPosition, WindowedDocumentLayout layout) =>
        Surface.BeginWindowedDocumentAsync(path, keepPosition, layout, CancellationToken.None);

    /// <summary>Streams the file again the way a reload after a change on disk does, asking the page to keep the reading position.</summary>
    public Task ReloadKeepingPositionAsync(string path) => StreamAsync(path, true, _ => { }).WaitAsync(LoadTimeout);

    /// <summary>Shows the file's new text the way a live edit does, asking the page to keep the sections that did not change.</summary>
    public async Task RefreshAsync(string path)
    {
        var text = await File.ReadAllTextAsync(path);
        var sections = SectionStreamer.Stream(renderer.Render(text, CancellationToken.None), CancellationToken.None);
        await Surface.RefreshDocumentAsync(path, sections, _ => { }, CancellationToken.None).WaitAsync(LoadTimeout);
    }

    /// <summary>Samples the element's viewport offset in rendered frames until it holds still, so restores and lazy layout have finished.</summary>
    public async Task<double> SettledTopAsync(string id)
    {
        // A script reading layout between frames can see a state the page never paints, so only frame samples count.
        var deadline = DateTime.UtcNow + LoadTimeout;
        while (true)
        {
            await EvaluateAsync(MarkdownSurfaceTestScripts.SampleTop(id, SettledFrames));
            await WaitUntilAsync(MarkdownSurfaceTestScripts.TopSampled, $"frames showing #{id}");
            var samples = (await EvaluateAsync(MarkdownSurfaceTestScripts.TopSamples)).EnumerateArray().Select(sample => sample.GetDouble()).ToList();
            if (samples.Max() - samples.Min() < SettledTolerance)
            {
                return samples[^1];
            }

            Assert.True(DateTime.UtcNow < deadline, $"#{id} never stopped moving. Console: {string.Join(" | ", ConsoleProblems)}");
        }
    }

    private async Task StreamAsync(string path, bool keepPosition, Action<MarkdownSection> sectionShown)
    {
        var text = await File.ReadAllTextAsync(path);
        var sections = SectionStreamer.Stream(renderer.Render(text, CancellationToken.None), CancellationToken.None);
        await Surface.ShowDocumentAsync(path, keepPosition, sections, sectionShown, CancellationToken.None);
    }

    public async Task<JsonElement> EvaluateAsync(string script)
    {
        var json = await WebView.CoreWebView2.ExecuteScriptAsync(script);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public Task WaitUntilAsync(string script, string description) =>
        WaitUntilAsync(async () => (await EvaluateAsync(script)).ValueKind == JsonValueKind.True, description);

    public Task WaitUntilAsync(Func<bool> condition, string description) =>
        WaitUntilAsync(() => Task.FromResult(condition()), description);

    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTime.UtcNow + LoadTimeout;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}. Console: {string.Join(" | ", ConsoleProblems)}");
            await Task.Delay(PollInterval);
        }
    }

    public async ValueTask DisposeAsync()
    {
        var environment = ownedEnvironment is null ? null : WebView.CoreWebView2?.Environment;
        var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (environment is not null)
        {
            environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();
        }

        WebView.Dispose();
        hostWindow.Dispose();
        ownedEnvironment?.Dispose();

        // The profile folder can only be deleted once the browser processes are gone.
        if (environment is not null)
        {
            await browserExited.Task.WaitAsync(BrowserExitTimeout);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    private void OnCoreWebView2InitializationCompleted(object? sender, CoreWebView2InitializationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            // AttachAsync rethrows the initialization failure to the test.
            return;
        }

        var core = WebView.CoreWebView2;
        core.WebMessageReceived += (_, args) => RecordPageMessage(args.WebMessageAsJson);
        core.GetDevToolsProtocolEventReceiver(ConsoleEvent).DevToolsProtocolEventReceived += (_, args) => RecordConsole(args.ParameterObjectAsJson);
        core.GetDevToolsProtocolEventReceiver(ExceptionEvent).DevToolsProtocolEventReceived += (_, args) => ConsoleProblems.Add(args.ParameterObjectAsJson);
        core.GetDevToolsProtocolEventReceiver(LogEvent).DevToolsProtocolEventReceived += (_, args) => RecordLog(args.ParameterObjectAsJson);
        pendingSetup.Add(core.AddScriptToExecuteOnDocumentCreatedAsync(ProbeScript));
        pendingSetup.Add(core.CallDevToolsProtocolMethodAsync(EnableRuntime, EmptyParameters));
        pendingSetup.Add(core.CallDevToolsProtocolMethodAsync(EnableLog, EmptyParameters));
    }

    private void RecordPageMessage(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("type", out var type))
        {
            PageMessageTypes.Add(type.GetString() ?? string.Empty);
        }
    }

    private void RecordConsole(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (ProblemConsoleTypes.Contains(document.RootElement.GetProperty("type").GetString()))
        {
            ConsoleProblems.Add(json);
        }
    }

    private void RecordLog(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (ProblemLogLevels.Contains(document.RootElement.GetProperty("entry").GetProperty("level").GetString()))
        {
            ConsoleProblems.Add(json);
        }
    }
}

/// <summary>Page scripts the surface tests evaluate; each returns JSON-serializable facts about the live DOM.</summary>
internal static class MarkdownSurfaceTestScripts
{
    public const int TwoStepsIn = -100;
    public const int OneStepOut = 50;

    public const string EnhancementsDone = """
        (() => document.querySelectorAll('.diagram[data-rendered="true"] svg').length === 2
            && document.querySelectorAll('.math.rendered').length === 2
            && document.querySelector('.code-block code.hljs') !== null)()
        """;

    public const string ImageLoaded = """
        (() => {
            const image = document.querySelector('#doc img');
            if (!image) {
                return false;
            }

            image.scrollIntoView();
            return image.complete && image.naturalWidth > 0;
        })()
        """;

    public const string MermaidSvgId = "document.querySelector('.diagram[data-kind=\"mermaid\"] svg')?.id ?? ''";

    public const string FontSize = "parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--font-size'))";

    public const string PixelRatio = "window.devicePixelRatio";

    public const string PageFacts = """
        (() => {
            const all = selector => document.querySelectorAll(selector);
            const image = document.querySelector('#doc img');
            const probe = window.__surfaceProbe;
            return {
                codeBlocks: all('.code-block').length,
                highlighted: all('.code-block code.hljs').length,
                highlightTokens: all('.code-block code.hljs span[class^="hljs-"]').length,
                tables: all('.table-wrap > table').length,
                headerAlignments: [...all('.table-wrap th')].map(cell => cell.style.textAlign),
                mermaid: all('.diagram[data-kind="mermaid"][data-rendered="true"] svg').length,
                graphviz: all('.diagram[data-kind="graphviz"][data-rendered="true"] svg').length,
                diagramErrors: all('.diagram-error').length,
                katex: all('.katex').length,
                displayMath: all('.katex-display').length,
                alerts: all('.markdown-alert').length,
                headingIds: [...all('#doc h1, #doc h2')].map(heading => heading.id),
                baseHref: document.getElementById('doc-base').href,
                imageSource: image?.src ?? '',
                imageWidth: image?.naturalWidth ?? 0,
                probeInstalled: probe !== undefined,
                cspViolations: probe?.csp ?? [],
                pageErrors: probe?.errors ?? [],
            };
        })()
        """;

    public const string FrozenMessageType = "testFrozen";

    /// <summary>Blocks the page's only thread after telling the host, so nothing the host posts meanwhile is handled or acknowledged.</summary>
    public static string Freeze(int milliseconds) =>
        $"(() => {{ chrome.webview.postMessage({{ type: '{FrozenMessageType}' }}); const end = Date.now() + {milliseconds}; while (Date.now() < end) {{ }} return true; }})()";

    public const string LocationHref = "location.href";

    public const string FirstHeadingText = "document.querySelector('#doc h1')?.textContent ?? ''";

    /// <summary>Plays dragenter, dragleave, dragenter, dragover and drop with an empty DataTransfer; a synthetic event cannot carry real files.</summary>
    public const string DragSequence = """
        (() => {
            const target = document.getElementById('doc');
            const overlay = document.getElementById('drop-overlay');
            const fire = type => !target.dispatchEvent(new DragEvent(type, { bubbles: true, cancelable: true, dataTransfer: new DataTransfer() }));
            const result = {};
            result.enterPrevented = fire('dragenter');
            result.shownAfterEnter = !overlay.hidden;
            fire('dragleave');
            result.hiddenAfterLeave = overlay.hidden;
            fire('dragenter');
            result.overPrevented = fire('dragover');
            result.shownWhileOver = !overlay.hidden;
            result.dropPrevented = fire('drop');
            result.hiddenAfterDrop = overlay.hidden;
            return result;
        })()
        """;

    public static string ThemeIs(string theme) => $"document.documentElement.dataset.theme === {JsonSerializer.Serialize(theme)}";

    public static string TopOf(string id) => $"document.getElementById({JsonSerializer.Serialize(id)}).getBoundingClientRect().top";

    /// <summary>Records the element's viewport offset in each of the next rendered frames.</summary>
    public static string SampleTop(string id, int frames) => $$"""
        (() => {
            const target = document.getElementById({{JsonSerializer.Serialize(id)}});
            window.__topSamples = [];
            window.__topSampled = false;
            const sample = () => {
                window.__topSamples.push(target.getBoundingClientRect().top);
                if (window.__topSamples.length < {{frames}}) {
                    requestAnimationFrame(sample);
                    return;
                }

                window.__topSampled = true;
            };
            requestAnimationFrame(sample);
            return true;
        })()
        """;

    public const string TopSampled = "window.__topSampled === true";

    public const string TopSamples = "window.__topSamples";

    /// <summary>Scrolls like a reader would and keeps aiming until the heading rests the given distance below the top, since off-screen sections only have estimated heights.</summary>
    public static string Park(string id, int offset) => $$"""
        (() => {
            window.__parked = false;
            const target = document.getElementById({{JsonSerializer.Serialize(id)}});
            let steadyFrames = 0;
            const aim = () => {
                const drift = target.getBoundingClientRect().top - {{offset}};
                steadyFrames = Math.abs(drift) < 1 ? steadyFrames + 1 : 0;
                if (steadyFrames === 0) {
                    scrollBy(0, drift);
                }

                if (steadyFrames >= 3) {
                    window.__parked = true;
                    return;
                }

                requestAnimationFrame(aim);
            };
            target.scrollIntoView({ block: 'start' });
            requestAnimationFrame(aim);
            return true;
        })()
        """;

    public const string Parked = "window.__parked === true";

    public const string LazyBlocks = """
        (() => ({
            diagrams: document.querySelectorAll('.diagram').length,
            renderedDiagrams: document.querySelectorAll('.diagram[data-rendered="true"] svg').length,
            math: document.querySelectorAll('.math').length,
            renderedMath: document.querySelectorAll('.math.rendered').length,
            code: document.querySelectorAll('.code-block code[class*="language-"]').length,
            highlightedCode: document.querySelectorAll('.code-block code.hljs').length,
        }))()
        """;

    /// <summary>Counts how many times content is put into the document, which is once per batch of sections rather than once per section.</summary>
    public const string CountInsertions = """
        (() => {
            window.__insertions = 0;
            new MutationObserver(records => {
                for (const record of records) {
                    if (record.addedNodes.length > 0) {
                        window.__insertions++;
                    }
                }
            }).observe(document.getElementById('doc'), { childList: true });
            return true;
        })()
        """;

    public const string InsertionFacts = """
        (() => ({
            insertions: window.__insertions,
            chunks: document.querySelectorAll('#doc > .chunk').length,
        }))()
        """;

    /// <summary>Keeps scrolling to the bottom until it holds still, since skipped sections only have estimated heights until they render.</summary>
    public const string ScrollToEnd = """
        (() => {
            window.__atEnd = false;
            let steadyFrames = 0;
            const aim = () => {
                const end = document.documentElement.scrollHeight - innerHeight;
                steadyFrames = Math.abs(scrollY - end) < 2 ? steadyFrames + 1 : 0;
                if (steadyFrames === 0) {
                    scrollTo(0, end);
                }

                if (steadyFrames >= 5) {
                    window.__atEnd = true;
                    return;
                }

                requestAnimationFrame(aim);
            };
            requestAnimationFrame(aim);
            return true;
        })()
        """;

    public const string AtEnd = "window.__atEnd === true";

    /// <summary>Replaces the clipboard API with a recorder, clicks the first copy button, and reports the label right after.</summary>
    public const string ClickFirstCopyButton = """
        (() => {
            window.__copied = [];
            Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: text => { window.__copied.push(text); return Promise.resolve(); } } });
            const button = document.querySelector('.code-copy');
            if (!button) {
                return false;
            }

            button.scrollIntoView();
            button.click();
            return true;
        })()
        """;

    public const string CopyResult = """
        (() => ({
            copied: window.__copied ?? [],
            label: document.querySelector('.code-copy .code-copy-label')?.textContent ?? '',
            code: document.querySelector('.code-block pre code')?.textContent ?? '',
        }))()
        """;

    public const string Overflow = """
        (() => {
            const wrap = document.querySelector('.table-wrap');
            const pre = document.querySelector('.code-block pre');
            return {
                tableOverflowX: getComputedStyle(wrap).overflowX,
                tableScrolls: wrap.scrollWidth > wrap.clientWidth,
                tableFitsWidth: wrap.getBoundingClientRect().width <= document.getElementById('doc').getBoundingClientRect().width,
                preOverflowX: getComputedStyle(pre).overflowX,
                preScrolls: pre.scrollWidth > pre.clientWidth,
                preFitsWidth: pre.getBoundingClientRect().width <= document.getElementById('doc').getBoundingClientRect().width,
            };
        })()
        """;

    public const string Colors = """
        (() => {
            const style = selector => getComputedStyle(document.querySelector(selector));
            return {
                page: style('body').backgroundColor,
                text: style('body').color,
                code: style('.code-block').backgroundColor,
                tableHeader: style('.table-wrap thead th').backgroundColor,
                link: style('#doc a').color,
                keyword: style('.code-block .hljs-keyword').color,
            };
        })()
        """;

    public const string CodeHighlighted = "document.querySelector('.code-block .hljs-keyword') !== null";

    public const string PrintReadyMessageType = "printReady";

    public const string DetailsFacts = """
        (() => ({
            details: document.querySelectorAll('#doc details').length,
            paragraphsInside: document.querySelectorAll('#doc details > p').length,
            afterIsOutside: document.getElementById('after-details')?.closest('details') === null,
        }))()
        """;

    /// <summary>Draws the first Mermaid diagram, then switches to dark from inside Mermaid's render of the second, after the theme was already read.</summary>
    public const string SwitchThemeDuringSecondMermaidRender = """
        (async () => {
            const diagrams = await import('https://app.example/js/diagrams.js');
            const appearance = await import('https://app.example/js/appearance.js');
            const mermaid = (await import('https://app.example/vendor/mermaid/mermaid.esm.min.mjs')).default;
            const [first, second] = document.querySelectorAll('.diagram[data-kind="mermaid"]');
            await diagrams.renderDiagram(first);
            const render = mermaid.render;
            mermaid.render = (...args) => {
                mermaid.render = render;
                appearance.applyAppearance({ theme: 'dark', bodyFont: 'Segoe UI', codeFont: 'Consolas', fontSize: 16 });
                return render.apply(mermaid, args);
            };
            await diagrams.renderDiagram(second);
            window.__racedStyle = second.querySelector('svg style')?.textContent ?? '';
            window.__raceFinished = true;
        })();
        true
        """;

    public const string RaceFinished = "window.__raceFinished === true";

    public static string RacedStyleContains(string fragment) => $"window.__racedStyle.includes({JsonSerializer.Serialize(fragment)})";

    public static string SecondMermaidStyleContains(string fragment) =>
        $"(document.querySelectorAll('.diagram[data-kind=\"mermaid\"]')[1]?.querySelector('svg style')?.textContent ?? '').includes({JsonSerializer.Serialize(fragment)})";

    public static string Wheel(bool withControl, int deltaY) =>
        $"window.dispatchEvent(new WheelEvent('wheel', {{ ctrlKey: {(withControl ? "true" : "false")}, deltaY: {deltaY}, cancelable: true }}))";

    public static string KeyDowns(IEnumerable<string> inits) =>
        $"[{string.Join(", ", inits)}].map(init => window.dispatchEvent(new KeyboardEvent('keydown', {{ ...init, bubbles: true, cancelable: true }})))";

    public static string Click(string href) =>
        $"(() => {{ const link = document.querySelector('#doc a[href=' + JSON.stringify({JsonSerializer.Serialize(href)}) + ']'); if (!link) {{ return false; }} link.click(); return true; }})()";

    public const string DocPaddingBottom = "parseFloat(getComputedStyle(document.getElementById('doc')).paddingBottom)";

    /// <summary>Scrolls like a reader would until the page rests at its end, since off-screen sections only have estimated heights that change as they render.</summary>
    public const string ParkAtEnd = """
        (() => {
            window.__parked = false;
            let steadyFrames = 0;
            const aim = () => {
                const drift = document.documentElement.scrollHeight - innerHeight - scrollY;
                steadyFrames = Math.abs(drift) < 1 ? steadyFrames + 1 : 0;
                if (steadyFrames === 0) {
                    scrollBy(0, drift);
                }

                if (steadyFrames >= 5) {
                    window.__parked = true;
                    return;
                }

                requestAnimationFrame(aim);
            };
            requestAnimationFrame(aim);
            return true;
        })()
        """;

    /// <summary>Distance from the bottom of the document's last block to the bottom of the viewport.</summary>
    public const string LastBlockGap = """
        (() => {
            const chunks = document.querySelectorAll('#doc > .chunk');
            return innerHeight - chunks[chunks.length - 1].lastElementChild.getBoundingClientRect().bottom;
        })()
        """;

    public static string DocPaddingIs(double pixels) =>
        $"Math.abs(parseFloat(getComputedStyle(document.getElementById('doc')).paddingBottom) - {pixels.ToString(CultureInfo.InvariantCulture)}) < 0.5";

    public static string BottomInsetIs(double pixels) =>
        $"Math.abs(parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--bottom-inset')) - {pixels.ToString(CultureInfo.InvariantCulture)}) < 0.01";

    /// <summary>Scrolls like a reader would until the paragraph holding the text ends the given distance above the bottom of the viewport.</summary>
    public static string ParkAboveBottom(string text, int gap) => $$"""
        (() => {
            window.__parked = false;
            const target = {{ParagraphWith(text)}};
            let steadyFrames = 0;
            const aim = () => {
                const drift = target.getBoundingClientRect().bottom - (innerHeight - {{gap}});
                steadyFrames = Math.abs(drift) < 1 ? steadyFrames + 1 : 0;
                if (steadyFrames === 0) {
                    scrollBy(0, drift);
                }

                if (steadyFrames >= 3) {
                    window.__parked = true;
                    return;
                }

                requestAnimationFrame(aim);
            };
            target.scrollIntoView({ block: 'end' });
            requestAnimationFrame(aim);
            return true;
        })()
        """;

    public static string GapBelow(string text) => $"innerHeight - {ParagraphWith(text)}.getBoundingClientRect().bottom";

    public static string DocumentSummary(string marker) => $$"""
        (() => ({
            title: document.querySelector('#doc h1')?.textContent ?? '',
            containsMarker: document.getElementById('doc').textContent.includes({{JsonSerializer.Serialize(marker)}}),
            baseHref: document.getElementById('doc-base').href,
        }))()
        """;

    private static string ParagraphWith(string text) =>
        $"[...document.querySelectorAll('#doc p')].find(paragraph => paragraph.textContent.includes({JsonSerializer.Serialize(text)}))";
}
