using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Messages = cMdViewer.Services.MarkdownSurfaceMessages;

namespace cMdViewer.Services;

/// <summary>Hosts the WebView2 reading surface and speaks the page's message protocol.</summary>
public sealed class MarkdownSurface : IMarkdownSurface
{
    // A reserved .example name: a .local one makes Chromium wait about two seconds on a multicast DNS lookup before the page commits.
    private const string AppHost = "app.example";
    private const string ViewerUrl = "https://app.example/viewer.html";
    private const string WebFolderName = "Web";

    // Deep enough that the page keeps parsing while the host steps aside for input between slices.
    private const int MaxPendingSections = 32;

    // Posting sections back to back would otherwise keep the UI thread too busy for input and timers.
    private static readonly TimeSpan InputSlice = TimeSpan.FromMilliseconds(30);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan PrintPreparationTimeout = TimeSpan.FromSeconds(5);

    private readonly MarkdownSurfaceEnvironment sharedEnvironment;
    private readonly Dictionary<string, string> mappedFolders = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? printReady;
    private WebView2? webView;
    private CoreWebView2? attachedCore;
    private CoreWebView2Find? attachedFind;
    private bool isDetached;
    private bool isVisible = true;
    private SurfaceAppearance? appearance;
    private double zoomFactor = 1.0;
    private double bottomInset;
    private DocumentLoad? currentLoad;
    private int generation;

    public MarkdownSurface(MarkdownSurfaceEnvironment sharedEnvironment)
    {
        this.sharedEnvironment = sharedEnvironment;
    }

    public event EventHandler<string?>? ActiveHeadingChanged;

    public event EventHandler<int>? ZoomStepRequested;

    public event EventHandler<string>? ShortcutInvoked;

    public event EventHandler<string>? LinkActivated;

    public event EventHandler<IReadOnlyList<string>>? FilesDropped;

    public event EventHandler<string>? ScriptFailed;

    public event EventHandler<FindState>? FindStateChanged;

    public event EventHandler<ImageSaveRequest>? ImageSaveRequested;

    public event EventHandler<SurfaceProcessFailure>? ProcessFailed;

    public event EventHandler<ChunkRequest>? ChunksRequested;

    public event EventHandler<ChunkRelease>? ChunksReleased;

    public event EventHandler<AnchorRequest>? AnchorMissing;

    public event EventHandler<ChunkFindCount>? ChunkFindCountReported;

    public int CurrentGeneration => generation;

    public double ZoomFactor
    {
        get => zoomFactor;
        set
        {
            zoomFactor = value;
            if (webView is not null)
            {
                webView.ZoomFactor = value;
            }

            PostBottomInset();
        }
    }

    /// <summary>Height in device-independent units that an overlay covers at the bottom of the page, which the page keeps below its last line.</summary>
    public double BottomInset
    {
        get => bottomInset;
        set
        {
            bottomInset = value;
            PostBottomInset();
        }
    }

    public async Task AttachAsync(WebView2 control)
    {
        AppStartupTrace.MarkTab(AppStartupTrace.AttachBegin, this);

        // IsReady can stall for seconds on a sleeping or lost drive, so the scan runs off the UI thread while WebView2 starts.
        var readyDrives = Task.Run(FindReadyLocalDrives);
        AppStartupTrace.MarkTabOnCompletion(readyDrives, AppStartupTrace.DrivesScanned, this);
        webView = control;
        if (appearance is not null)
        {
            control.DefaultBackgroundColor = ToDrawing(appearance.Background);
        }

        var environment = await sharedEnvironment.GetAsync();
        AppStartupTrace.MarkTab(AppStartupTrace.EnvironmentCreated, this);
        await control.EnsureCoreWebView2Async(environment);
        AppStartupTrace.MarkTab(AppStartupTrace.CoreReady, this);

        // This surface now keeps the browser running, so the startup spare has done its job.
        sharedEnvironment.ReleaseSpare();

        var core = control.CoreWebView2;
        ConfigureSettings(core);
        core.SetVirtualHostNameToFolderMapping(AppHost, Path.Combine(AppContext.BaseDirectory, WebFolderName), CoreWebView2HostResourceAccessKind.Allow);
        var drives = await readyDrives;

        // A tab closed while its drives were scanned must not subscribe handlers that nothing would remove again.
        if (isDetached)
        {
            return;
        }

        MapDrives(drives);
        AppStartupTrace.MarkTab(AppStartupTrace.DrivesMapped, this);
        Subscribe(core);
        ApplyMemoryTarget();

        // Dropped files reach the page, which reports them as FilesDropped; NavigationStarting still blocks navigating to one.
        control.AllowExternalDrop = true;
        control.ZoomFactor = zoomFactor;
        ApplyProfileTheme();
        core.Navigate(ViewerUrl);
        AppStartupTrace.MarkTab(AppStartupTrace.NavigateCalled, this);
    }

    /// <summary>Call before disposing the control: WebView2 keeps find handlers past its disposal, which would root the whole tab.</summary>
    public void Detach()
    {
        isDetached = true;
        webView = null;
        if (attachedCore is null || attachedFind is null)
        {
            return;
        }

        attachedCore.NavigationStarting -= OnNavigationStarting;
        attachedCore.NewWindowRequested -= OnNewWindowRequested;
        attachedCore.WebMessageReceived -= OnWebMessageReceived;
        attachedCore.ProcessFailed -= OnProcessFailed;
        attachedFind.MatchCountChanged -= OnFindChanged;
        attachedFind.ActiveMatchIndexChanged -= OnFindChanged;
        attachedCore = null;
        attachedFind = null;
    }

    /// <summary>A hidden surface lets WebView2 trim its renderer; its scripts keep running, so a background load still finishes.</summary>
    public void SetVisible(bool visible)
    {
        isVisible = visible;
        ApplyMemoryTarget();
    }

    public void ApplyAppearance(SurfaceAppearance value)
    {
        appearance = value;
        if (webView is null)
        {
            return;
        }

        // Set even while WebView2 is still starting, because the attach begins before the view has loaded.
        webView.DefaultBackgroundColor = ToDrawing(value.Background);
        if (webView.CoreWebView2 is null)
        {
            return;
        }

        ApplyProfileTheme();
        if (pageReady.Task.IsCompletedSuccessfully)
        {
            Post(ToMessage(value));
        }
    }

    public Task ShowDocumentAsync(
        string documentPath,
        bool keepPosition,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken) =>
        StreamDocumentAsync(documentPath, keepPosition, false, sections, sectionShown, cancellationToken);

    public Task RefreshDocumentAsync(
        string documentPath,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken) =>
        StreamDocumentAsync(documentPath, true, true, sections, sectionShown, cancellationToken);

    private async Task StreamDocumentAsync(
        string documentPath,
        bool keepPosition,
        bool patch,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken)
    {
        AppStartupTrace.MarkTab(AppStartupTrace.ShowBegin, this);
        var host = await PreparePageAsync(documentPath, cancellationToken);
        var load = StartLoad();

        // A newer document ends this load even when the caller never cancels it.
        using var loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, load.Superseded);
        var token = loadCancellation.Token;
        Post(new Messages.Begin(load.Generation, host.BaseUrl, keepPosition) { Patch = patch });
        AppStartupTrace.MarkTab(AppStartupTrace.BeginPosted, this);

        long? sliceStart = null;
        await foreach (var section in sections.WithCancellation(token))
        {
            await load.Window.WaitAsync(token);
            if (sliceStart is { } started && Stopwatch.GetElapsedTime(started) >= InputSlice)
            {
                await Dispatcher.Yield(DispatcherPriority.Input);

                // A newer load may have started while input ran, and its page must not receive this section.
                token.ThrowIfCancellationRequested();
                sliceStart = null;
            }

            sliceStart ??= Stopwatch.GetTimestamp();
            Post(new Messages.Section(load.Generation, section.Html));
            AppStartupTrace.MarkTabOnce(AppStartupTrace.FirstSectionPosted, this);
            sectionShown(section);
        }

        Post(new Messages.End(load.Generation));
        AppStartupTrace.MarkTab(AppStartupTrace.EndPosted, this);
        await load.Rendered.Task.WaitAsync(token);
    }

    public async Task BeginWindowedDocumentAsync(string documentPath, bool keepPosition, WindowedDocumentLayout layout, CancellationToken cancellationToken)
    {
        // The generation is taken before anything is awaited, so the caller can read it at once and start rendering chunks.
        var load = StartLoad();
        load.IsWindowed = true;
        using var loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, load.Superseded);
        var token = loadCancellation.Token;
        var host = await PreparePageAsync(documentPath, token);
        Post(new Messages.BeginWindowed(load.Generation, host.BaseUrl, keepPosition, layout.ChunkChars, layout.BudgetChars, layout.AnchorChunk, layout.AnchorId));
        foreach (var held in load.MarkBegun())
        {
            Post(held);
        }

        await load.WindowReady.Task.WaitAsync(token);
    }

    public void ShowChunk(int generation, int index, string html)
    {
        if (currentLoad is not { IsWindowed: true } load || load.Generation != generation)
        {
            return;
        }

        var chunk = new Messages.Chunk(generation, index, html);

        // A chunk rendered while the page still reloads for a new folder waits for the document to begin.
        if (!load.TryHold(chunk))
        {
            Post(chunk);
        }
    }

    public void ScrollToChunkHeading(int generation, int chunk, string id)
    {
        if (IsBegunWindowed(generation))
        {
            Post(new Messages.ScrollToChunkHeading(generation, chunk, id));
        }
    }

    public void HighlightFind(int generation, string term, int? activeChunk, int? activeOrdinal)
    {
        if (IsBegunWindowed(generation))
        {
            Post(new Messages.FindHighlight(generation, term, activeChunk, activeOrdinal));
        }
    }

    public void ClearFindHighlight(int generation)
    {
        if (IsBegunWindowed(generation))
        {
            Post(new Messages.FindClear(generation));
        }
    }

    public void ScrollToHeading(string id) => Post(new Messages.ScrollToId(id));

    public void ScrollBetweenHeadings(string? fromId, string? toId, double fraction) =>
        Post(new Messages.ScrollBetween(fromId, toId, fraction));

    public async Task FindAsync(string term)
    {
        var core = webView?.CoreWebView2;
        var find = core?.Find;
        if (core is null || find is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(term))
        {
            find.Stop();
            FindStateChanged?.Invoke(this, default);
            return;
        }

        var options = core.Environment.CreateFindOptions();
        options.FindTerm = term;
        options.ShouldHighlightAllMatches = true;
        options.SuppressDefaultFindDialog = true;
        await find.StartAsync(options);
    }

    public void FindNext() => webView?.CoreWebView2?.Find.FindNext();

    public void FindPrevious() => webView?.CoreWebView2?.Find.FindPrevious();

    public void StopFind()
    {
        webView?.CoreWebView2?.Find.Stop();
        FindStateChanged?.Invoke(this, default);
    }

    public Task PrintAsync() => PrintAsync(PrintPreparationTimeout);

    public async Task<bool> PrintAsync(TimeSpan preparationTimeout)
    {
        // A page that missed the deadline still prints what it has rather than nothing.
        var isPrepared = await PreparePrintAsync(preparationTimeout);
        webView?.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
        return isPrepared;
    }

    /// <summary>Asks the page to render every pending lazy block; true when it confirmed before the default timeout.</summary>
    public Task<bool> PreparePrintAsync() => PreparePrintAsync(PrintPreparationTimeout);

    /// <summary>Asks the page to render every pending lazy block; true when it confirmed within the given time.</summary>
    public async Task<bool> PreparePrintAsync(TimeSpan timeout)
    {
        if (webView?.CoreWebView2 is null || !pageReady.Task.IsCompletedSuccessfully)
        {
            return false;
        }

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        printReady = ready;
        Post(new Messages.PreparePrint());
        try
        {
            await ready.Task.WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(printReady, ready))
            {
                printReady = null;
            }
        }
    }

    public void Focus() => webView?.Focus();

    private async Task<DocumentVirtualHost> PreparePageAsync(string documentPath, CancellationToken cancellationToken)
    {
        await pageReady.Task.WaitAsync(cancellationToken);
        var host = DocumentVirtualHost.For(documentPath);
        if (MapFolder(host.HostName, host.RootFolder))
        {
            AppStartupTrace.MarkTab(AppStartupTrace.PageReload, this);

            // A mapping only reaches pages loaded after it was set, so the viewer reloads before this document streams.
            await ReloadPageAsync(cancellationToken);
        }

        return host;
    }

    private DocumentLoad StartLoad()
    {
        currentLoad?.Cancel();
        currentLoad = new DocumentLoad(++generation, MaxPendingSections);
        return currentLoad;
    }

    // A lost network share can stall and an empty removable drive refuses a mapping; their documents map on first open instead.
    private static List<string> FindReadyLocalDrives() =>
        DriveInfo.GetDrives()
            .Where(drive => drive.DriveType != DriveType.Network && drive.IsReady)
            .Select(drive => drive.RootDirectory.FullName)
            .ToList();

    /// <summary>Maps the local drives before the viewer loads, so their documents never need a reload to show images.</summary>
    private void MapDrives(IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            MapFolder(DocumentVirtualHost.DriveHostName(root[0]), root);
        }
    }

    /// <summary>Returns true when the mapping changed; UNC documents share one host name, so its folder is replaced as they change.</summary>
    private bool MapFolder(string hostName, string folder)
    {
        if (mappedFolders.TryGetValue(hostName, out var mapped) && string.Equals(mapped, folder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        webView!.CoreWebView2.SetVirtualHostNameToFolderMapping(hostName, folder, CoreWebView2HostResourceAccessKind.DenyCors);
        mappedFolders[hostName] = folder;
        return true;
    }

    private Task ReloadPageAsync(CancellationToken cancellationToken)
    {
        pageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        webView!.CoreWebView2.Navigate(ViewerUrl);
        return pageReady.Task.WaitAsync(cancellationToken);
    }

    private static void ConfigureSettings(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.IsZoomControlEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;

        // SmartScreen would send the address of every page to Microsoft.
        settings.IsReputationCheckingRequired = false;
#if DEBUG
        settings.AreDevToolsEnabled = true;
#else
        settings.AreDevToolsEnabled = false;
#endif
    }

    private void Subscribe(CoreWebView2 core)
    {
        // The same find object must be unsubscribed later, so it is read once.
        var find = core.Find;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessageReceived;
        core.ProcessFailed += OnProcessFailed;
        find.MatchCountChanged += OnFindChanged;
        find.ActiveMatchIndexChanged += OnFindChanged;
        attachedCore = core;
        attachedFind = find;
    }

    private void ApplyMemoryTarget()
    {
        if (attachedCore is null)
        {
            return;
        }

        attachedCore.MemoryUsageTargetLevel = isVisible ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    private void ApplyProfileTheme()
    {
        if (webView?.CoreWebView2 is { } core && appearance is not null)
        {
            core.Profile.PreferredColorScheme = appearance.IsDark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!string.Equals(e.Uri, ViewerUrl, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
        }
    }

    // Links leave the page through LinkActivated, so it never opens a window of its own.
    private static void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e) => e.Handled = true;

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var dropped = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(file => file.Path).ToList();
        if (dropped is { Count: > 0 })
        {
            FilesDropped?.Invoke(this, dropped);
            return;
        }

        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        Dispatch(message.RootElement);
    }

    private void Dispatch(JsonElement message)
    {
        var type = message.GetProperty("type").GetString();
        switch (type)
        {
            case Messages.ReadyType:
                OnPageReady();
                break;
            case Messages.SectionAckType when IsCurrent(message):
                AppStartupTrace.MarkTabOnce(AppStartupTrace.FirstSectionAcked, this);
                currentLoad!.Window.Release();
                break;
            case Messages.RenderedType when IsCurrent(message):
                AppStartupTrace.MarkTab(AppStartupTrace.Rendered, this);
                currentLoad!.Rendered.TrySetResult();
                break;
            case Messages.WindowReadyType when IsCurrent(message):
                currentLoad!.WindowReady.TrySetResult();
                break;
            case Messages.ChunksRequestedType when IsCurrent(message):
                ChunksRequested?.Invoke(this, new ChunkRequest(currentLoad!.Generation, ReadIndexes(message)));
                break;
            case Messages.ChunksReleasedType when IsCurrent(message):
                ChunksReleased?.Invoke(this, new ChunkRelease(currentLoad!.Generation, ReadIndexes(message)));
                break;
            case Messages.AnchorMissingType when IsCurrent(message):
                AnchorMissing?.Invoke(this, new AnchorRequest(currentLoad!.Generation, message.GetProperty("id").GetString()!));
                break;
            case Messages.ChunkFindCountType when IsCurrent(message):
                ChunkFindCountReported?.Invoke(this, ReadFindCount(message, currentLoad!.Generation));
                break;
            case Messages.ActiveHeadingType:
                ActiveHeadingChanged?.Invoke(this, message.GetProperty("id").GetString());
                break;
            case Messages.ZoomType:
                ZoomStepRequested?.Invoke(this, message.GetProperty("direction").GetInt32());
                break;
            case Messages.ShortcutType:
                ShortcutInvoked?.Invoke(this, message.GetProperty("name").GetString()!);
                break;
            case Messages.LinkType:
                LinkActivated?.Invoke(this, message.GetProperty("href").GetString()!);
                break;
            case Messages.ErrorType:
                ScriptFailed?.Invoke(this, message.GetProperty("message").GetString()!);
                break;
            case Messages.PrintReadyType:
                printReady?.TrySetResult();
                break;
            case Messages.SaveImageType:
                ImageSaveRequested?.Invoke(this, ReadImageSave(message));
                break;
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;

        // WebView2 restarts GPU, utility and frame processes itself, and a renderer busy with a huge document recovers on its own.
        if (kind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited))
        {
            return;
        }

        // The page and whatever it was streaming are gone, so the next document waits for a fresh viewer; earlier waiters keep theirs.
        if (pageReady.Task.IsCompleted)
        {
            pageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        currentLoad?.Cancel();
        var isReloading = kind == CoreWebView2ProcessFailedKind.RenderProcessExited;
        if (isReloading)
        {
            webView!.CoreWebView2.Navigate(ViewerUrl);
        }
        else
        {
            // Every call into a CoreWebView2 whose browser process exited throws, so the surface stops using it and fails every page wait from now on.
            webView = null;

            // Removing its handlers would throw as well, so they stay with the dead browser.
            attachedCore = null;
            attachedFind = null;
            pageReady.TrySetException(new SurfaceClosedException(kind.ToString()));

            // Marked observed, so a failure nobody waits for is never reported as an unobserved task exception.
            _ = pageReady.Task.Exception;
        }

        ProcessFailed?.Invoke(this, new SurfaceProcessFailure(kind.ToString(), isReloading));
    }

    private bool IsCurrent(JsonElement message) =>
        currentLoad is not null && message.GetProperty("generation").GetInt32() == currentLoad.Generation;

    private static ChunkFindCount ReadFindCount(JsonElement message, int generation) => new(
        generation,
        message.GetProperty("chunk").GetInt32(),
        message.GetProperty("term").GetString()!,
        message.GetProperty("count").GetInt32());

    private ImageSaveRequest ReadImageSave(JsonElement message)
    {
        var url = ReadText(message, "url");
        return new ImageSaveRequest(ReadText(message, "name") ?? string.Empty, ReadText(message, "svg"), ReadText(message, "png"), url, url is null ? null : MappedFileOf(url));
    }

    private static string? ReadText(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The local file an image URL stands for when it is served from a folder this surface mapped, and never one outside that folder.</summary>
    private string? MappedFileOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !mappedFolders.TryGetValue(uri.Host, out var folder))
        {
            return null;
        }

        var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);

        // A colon would name an alternate data stream of the file, not a file.
        if (relative.Contains(':'))
        {
            return null;
        }

        try
        {
            var root = Path.GetFullPath(folder);
            var full = Path.GetFullPath(Path.Combine(root, relative));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private bool IsBegunWindowed(int generation) =>
        currentLoad is { IsWindowed: true, IsBegun: true } load && load.Generation == generation;

    private static List<int> ReadIndexes(JsonElement message) =>
        [.. message.GetProperty("indexes").EnumerateArray().Select(index => index.GetInt32())];

    private void OnPageReady()
    {
        AppStartupTrace.MarkTab(AppStartupTrace.PageReady, this);
        if (appearance is not null)
        {
            Post(ToMessage(appearance));
        }

        // A fresh page starts without the inset, so only one that is in use is sent again.
        if (bottomInset > 0)
        {
            Post(ToInsetMessage());
        }

        pageReady.TrySetResult();
    }

    private void OnFindChanged(object? sender, object e)
    {
        if (attachedFind is not { } find)
        {
            return;
        }

        var count = find.MatchCount;
        FindStateChanged?.Invoke(this, new FindState(count, count > 0 ? Math.Max(find.ActiveMatchIndex, 0) : 0));
    }

    private void PostBottomInset()
    {
        if (pageReady.Task.IsCompletedSuccessfully)
        {
            Post(ToInsetMessage());
        }
    }

    // Zoom scales CSS pixels, so the inset shrinks in page units as the page grows.
    private Messages.BottomInset ToInsetMessage() => new(bottomInset / zoomFactor);

    private void Post<T>(T message)
    {
        webView?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonOptions));
    }

    private static Messages.Appearance ToMessage(SurfaceAppearance value) => new(
        value.IsDark ? "dark" : "light",
        value.BodyFont,
        value.CodeFont,
        value.FontSize,
        $"#{value.Accent.R:X2}{value.Accent.G:X2}{value.Accent.B:X2}");

    private static System.Drawing.Color ToDrawing(System.Windows.Media.Color color) =>
        System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);

    private sealed class DocumentLoad(int generation, int window)
    {
        private readonly CancellationTokenSource superseded = new();
        private readonly List<Messages.Chunk> heldChunks = [];

        public int Generation { get; } = generation;

        public SemaphoreSlim Window { get; } = new(window);

        public TaskCompletionSource Rendered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource WindowReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>True for a windowed document, which is served chunk by chunk instead of streamed.</summary>
        public bool IsWindowed { get; set; }

        /// <summary>True once the page was told to begin the document.</summary>
        public bool IsBegun { get; private set; }

        public CancellationToken Superseded => superseded.Token;

        public void Cancel() => superseded.Cancel();

        /// <summary>Keeps the chunk for later and returns true while the page has not begun the document.</summary>
        public bool TryHold(Messages.Chunk chunk)
        {
            if (IsBegun)
            {
                return false;
            }

            heldChunks.Add(chunk);
            return true;
        }

        /// <summary>Marks the document as begun and hands back the chunks that arrived before.</summary>
        public Messages.Chunk[] MarkBegun()
        {
            IsBegun = true;
            var held = heldChunks.ToArray();
            heldChunks.Clear();
            return held;
        }
    }
}
