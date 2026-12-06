using System.Windows.Media;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

internal sealed class FakeMarkdownSurface : IMarkdownSurface
{
    private readonly Lock gate = new();
    private readonly List<SurfaceShowCall> shows = [];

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

    /// <summary>Counts up with every windowed begin, as the real surface does with every load.</summary>
    public int CurrentGeneration { get; set; }

    public double ZoomFactor { get; set; } = 1.0;

    /// <summary>When set, the next ShowDocumentAsync waits for it before draining, simulating a load still in flight.</summary>
    public TaskCompletionSource? HoldNextShow { get; set; }

    /// <summary>When set, the next windowed begin completes only when it does, simulating a page that has not got its first chunks yet.</summary>
    public TaskCompletionSource? HoldNextWindowedBegin { get; set; }

    /// <summary>Called with the number of sections shown so far, right after each one is handed to the view model.</summary>
    public Action<int>? AfterSectionShown { get; set; }

    /// <summary>When set, a load waits at the gate once it has shown this many sections, simulating a load stuck mid-document.</summary>
    public SectionHold? HoldAfterSections { get; set; }

    /// <summary>When set, every ShowDocumentAsync fails at once, as the real surface does after its browser process exited.</summary>
    public string? ClosedKind { get; set; }

    public List<SurfaceAppearance> Appearances { get; } = [];

    public List<string> ScrolledTo { get; } = [];

    /// <summary>Every live refresh of the shown document, as the surface got it.</summary>
    public List<SurfaceShowCall> Refreshes { get; } = [];

    public List<SurfaceScrollBetween> ScrollsBetween { get; } = [];

    public List<SurfaceWindowedBegin> WindowedBegins { get; } = [];

    public List<SurfaceShownChunk> ShownChunks { get; } = [];

    public List<SurfaceChunkScroll> ChunkScrolls { get; } = [];

    public List<SurfaceFindHighlight> FindHighlights { get; } = [];

    public List<int> FindClears { get; } = [];

    public List<string> FindTerms { get; } = [];

    public int FindNextCount { get; private set; }

    public int FindPreviousCount { get; private set; }

    public int StopFindCount { get; private set; }

    public int PrintCount { get; private set; }

    /// <summary>The page wait each print asked for through the overload that takes one; empty for a print that used the default.</summary>
    public List<TimeSpan> PrintTimeouts { get; } = [];

    /// <summary>What a print with a timeout reports: whether the page confirmed before the deadline.</summary>
    public bool IsPrintPrepared { get; set; } = true;

    /// <summary>When set, the next print with a timeout completes only when it does, simulating a page still preparing.</summary>
    public TaskCompletionSource<bool>? HoldNextPrint { get; set; }

    public int FocusCount { get; private set; }

    public IReadOnlyList<SurfaceShowCall> Shows
    {
        get
        {
            lock (gate)
            {
                return shows.ToArray();
            }
        }
    }

    public bool HasSubscribers =>
        ActiveHeadingChanged is not null
        || ZoomStepRequested is not null
        || ShortcutInvoked is not null
        || LinkActivated is not null
        || FilesDropped is not null
        || ScriptFailed is not null
        || FindStateChanged is not null
        || ProcessFailed is not null
        || ChunksRequested is not null
        || ChunksReleased is not null
        || AnchorMissing is not null
        || ChunkFindCountReported is not null
        || ImageSaveRequested is not null;

    public void ApplyAppearance(SurfaceAppearance appearance) => Appearances.Add(appearance);

    public async Task ShowDocumentAsync(
        string documentPath,
        bool keepPosition,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken)
    {
        if (ClosedKind is not null)
        {
            throw new SurfaceClosedException(ClosedKind);
        }

        var call = new SurfaceShowCall(documentPath, keepPosition, cancellationToken);
        lock (gate)
        {
            shows.Add(call);
        }

        var hold = HoldNextShow;
        HoldNextShow = null;
        if (hold is not null)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        await foreach (var section in sections.WithCancellation(cancellationToken))
        {
            call.Sections.Add(section);
            sectionShown(section);
            AfterSectionShown?.Invoke(call.Sections.Count);
            if (HoldAfterSections is { } holdAfter && call.Sections.Count == holdAfter.Count)
            {
                await holdAfter.Gate.Task.WaitAsync(cancellationToken);
            }
        }
    }

    public async Task RefreshDocumentAsync(
        string documentPath,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken)
    {
        if (ClosedKind is not null)
        {
            throw new SurfaceClosedException(ClosedKind);
        }

        var call = new SurfaceShowCall(documentPath, true, cancellationToken);
        lock (gate)
        {
            Refreshes.Add(call);
        }

        await foreach (var section in sections.WithCancellation(cancellationToken))
        {
            call.Sections.Add(section);
            sectionShown(section);
        }
    }

    public Task BeginWindowedDocumentAsync(string documentPath, bool keepPosition, WindowedDocumentLayout layout, CancellationToken cancellationToken)
    {
        if (ClosedKind is not null)
        {
            throw new SurfaceClosedException(ClosedKind);
        }

        CurrentGeneration++;
        WindowedBegins.Add(new SurfaceWindowedBegin(documentPath, keepPosition, layout, cancellationToken));
        var hold = HoldNextWindowedBegin;
        HoldNextWindowedBegin = null;
        return hold is null ? Task.CompletedTask : hold.Task.WaitAsync(cancellationToken);
    }

    public void ShowChunk(int generation, int index, string html) => ShownChunks.Add(new SurfaceShownChunk(generation, index, html));

    public void ScrollToChunkHeading(int generation, int chunk, string id) => ChunkScrolls.Add(new SurfaceChunkScroll(generation, chunk, id));

    public void HighlightFind(int generation, string term, int? activeChunk, int? activeOrdinal) =>
        FindHighlights.Add(new SurfaceFindHighlight(generation, term, activeChunk, activeOrdinal));

    public void ClearFindHighlight(int generation) => FindClears.Add(generation);

    public void ScrollToHeading(string id) => ScrolledTo.Add(id);

    public void ScrollBetweenHeadings(string? fromId, string? toId, double fraction) => ScrollsBetween.Add(new SurfaceScrollBetween(fromId, toId, fraction));

    public Task FindAsync(string term)
    {
        FindTerms.Add(term);
        return Task.CompletedTask;
    }

    public void FindNext() => FindNextCount++;

    public void FindPrevious() => FindPreviousCount++;

    public void StopFind() => StopFindCount++;

    public Task PrintAsync()
    {
        PrintCount++;
        return Task.CompletedTask;
    }

    public Task<bool> PrintAsync(TimeSpan preparationTimeout)
    {
        PrintCount++;
        PrintTimeouts.Add(preparationTimeout);
        var hold = HoldNextPrint;
        HoldNextPrint = null;
        return hold is null ? Task.FromResult(IsPrintPrepared) : hold.Task;
    }

    public void Focus() => FocusCount++;

    public void RaiseImageSave(ImageSaveRequest request) => ImageSaveRequested?.Invoke(this, request);

    public void RaiseActiveHeading(string? id) => ActiveHeadingChanged?.Invoke(this, id);

    public void RaiseZoomStep(int direction) => ZoomStepRequested?.Invoke(this, direction);

    public void RaiseShortcut(string name) => ShortcutInvoked?.Invoke(this, name);

    public void RaiseLink(string href) => LinkActivated?.Invoke(this, href);

    public void RaiseFilesDropped(IReadOnlyList<string> paths) => FilesDropped?.Invoke(this, paths);

    public void RaiseScriptFailed(string message) => ScriptFailed?.Invoke(this, message);

    public void RaiseFindState(FindState state) => FindStateChanged?.Invoke(this, state);

    public void RaiseProcessFailed(SurfaceProcessFailure failure) => ProcessFailed?.Invoke(this, failure);

    public void RaiseChunksRequested(ChunkRequest request) => ChunksRequested?.Invoke(this, request);

    public void RaiseChunksReleased(ChunkRelease release) => ChunksReleased?.Invoke(this, release);

    public void RaiseAnchorMissing(AnchorRequest request) => AnchorMissing?.Invoke(this, request);

    public void RaiseChunkFindCount(ChunkFindCount count) => ChunkFindCountReported?.Invoke(this, count);
}

internal sealed record SurfaceScrollBetween(string? FromId, string? ToId, double Fraction);

internal sealed record SurfaceFindHighlight(int Generation, string Term, int? ActiveChunk, int? ActiveOrdinal);

internal sealed record SurfaceWindowedBegin(string Path, bool KeepPosition, WindowedDocumentLayout Layout, CancellationToken Token);

internal sealed record SurfaceShownChunk(int Generation, int Index, string Html);

internal sealed record SurfaceChunkScroll(int Generation, int Chunk, string Id);

internal sealed record SectionHold(int Count, TaskCompletionSource Gate);

internal sealed class SurfaceShowCall(string path, bool keepPosition, CancellationToken token)
{
    public string Path { get; } = path;

    public bool KeepPosition { get; } = keepPosition;

    public CancellationToken Token { get; } = token;

    public List<MarkdownSection> Sections { get; } = [];

    public string Html => string.Concat(Sections.Select(section => section.Html));
}

/// <summary>Reads real files so the document watcher has something to watch, with an injectable failure.</summary>
internal sealed class FakeDocumentReader : IDocumentReader
{
    public const string EncodingName = "UTF-8";

    public Exception? Failure { get; set; }

    /// <summary>The encoding every read reports, which a save then writes the file in.</summary>
    public System.Text.Encoding Encoding { get; set; } = DocumentEncodings.Utf8;

    /// <summary>How many reads were asked for, so a test can tell that the document watcher got as far as reading.</summary>
    public int Reads => Volatile.Read(ref reads);

    private int reads;

    /// <summary>When set, the next read returns this task instead of reading, simulating a read still in flight.</summary>
    public TaskCompletionSource<DocumentSource>? PendingRead { get; set; }

    public Task<DocumentSource> ReadAsync(string path, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref reads);
        var pending = PendingRead;
        PendingRead = null;
        if (pending is not null)
        {
            return pending.Task;
        }

        if (Failure is not null)
        {
            return Task.FromException<DocumentSource>(Failure);
        }

        var fullPath = Path.GetFullPath(path);
        var text = File.ReadAllText(fullPath);
        return Task.FromResult(new DocumentSource(fullPath, text, EncodingName, new FileInfo(fullPath).Length, Encoding));
    }
}

/// <summary>Renders with the real renderer and records, per render, what its worker produced and when it let go.</summary>
internal sealed class ObservedDocumentRenderer : IMarkdownDocumentRenderer
{
    private readonly MarkdownDocumentRenderer inner = new();
    private readonly Lock gate = new();
    private readonly List<RenderObservation> renders = [];

    public IReadOnlyList<RenderObservation> Renders
    {
        get
        {
            lock (gate)
            {
                return renders.ToArray();
            }
        }
    }

    public IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken)
    {
        var observation = new RenderObservation();
        lock (gate)
        {
            renders.Add(observation);
        }

        return observation.Observe(inner.Render(markdown, cancellationToken));
    }

    public MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken) => inner.OpenWindowed(markdown, cancellationToken);
}

/// <summary>What one render did: how many sections it handed out and whether its enumeration has ended.</summary>
internal sealed class RenderObservation
{
    private int produced;

    public int Produced => Volatile.Read(ref produced);

    public TaskCompletionSource FirstProduced { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IEnumerable<MarkdownSection> Observe(IEnumerable<MarkdownSection> sections)
    {
        try
        {
            foreach (var section in sections)
            {
                Interlocked.Increment(ref produced);
                FirstProduced.TrySetResult();
                yield return section;
            }
        }
        finally
        {
            Ended.TrySetResult();
        }
    }
}

/// <summary>Answers from the real disk and records every path the view model looked up.</summary>
internal sealed class FakeFileProbe : IFileProbe
{
    private readonly Lock gate = new();
    private readonly List<string> probed = [];

    public IReadOnlyList<string> Probed
    {
        get
        {
            lock (gate)
            {
                return probed.ToArray();
            }
        }
    }

    public bool FileExists(string path)
    {
        lock (gate)
        {
            probed.Add(path);
        }

        return File.Exists(path);
    }
}

internal sealed class FakeThemeService : IThemeService
{
    public event EventHandler? Changed;

    public bool IsDark { get; set; }

    public Color Accent { get; set; } = Colors.SteelBlue;

    public Color Surface { get; set; } = Colors.White;

    public bool HasSubscribers => Changed is not null;

    public void Start()
    {
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeFileDialogService : IFileDialogService
{
    public string? NextPick { get; set; }

    public int PickCount { get; private set; }

    /// <summary>Runs where the modal dialog would start its message loop.</summary>
    public Action? Picking { get; set; }

    public string? PickMarkdownFile()
    {
        PickCount++;
        Picking?.Invoke();
        return NextPick;
    }

    /// <summary>What the next Save dialog answers, where null stands for a cancel.</summary>
    public string? NextSavePick { get; set; }

    public List<(string Title, string FileName, string Filter)> SavePicks { get; } = [];

    public string? PickSaveFile(string title, string fileName, string filter)
    {
        SavePicks.Add((title, fileName, filter));
        return NextSavePick;
    }
}

internal sealed class FakeWindowService : IWindowService
{
    public int SettingsShownCount { get; private set; }

    public int AboutShownCount { get; private set; }

    public List<string> ShownPrintPaths { get; } = [];

    public void ShowSettings() => SettingsShownCount++;

    public void ShowAbout() => AboutShownCount++;

    public void ShowPrintWindow(string documentPath) => ShownPrintPaths.Add(documentPath);
}

/// <summary>Runs marshalled work inline and holds every yield until the test drains it, which stands for the end of a WebView2 callback.</summary>
internal sealed class FakeUiDispatcher : IUiDispatcher
{
    private readonly Lock gate = new();
    private readonly Queue<TaskCompletionSource> yields = new();
    private int runCount;

    /// <summary>How many marshalled actions have finished, from any thread.</summary>
    public int RunCount => Volatile.Read(ref runCount);

    public int PendingYields
    {
        get
        {
            lock (gate)
            {
                return yields.Count;
            }
        }
    }

    public void Run(Action action)
    {
        action();
        Interlocked.Increment(ref runCount);
    }

    public Task YieldAsync()
    {
        var yielded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            yields.Enqueue(yielded);
        }

        return yielded.Task;
    }

    /// <summary>Lets every held yield continue, in the order they were requested.</summary>
    public void Drain()
    {
        while (true)
        {
            TaskCompletionSource next;
            lock (gate)
            {
                if (yields.Count == 0)
                {
                    return;
                }

                next = yields.Dequeue();
            }

            next.SetResult();
        }
    }
}

internal sealed class FakeExternalLauncher : IExternalLauncher
{
    public bool AcceptsUris { get; set; } = true;

    public List<Uri> OpenedUris { get; } = [];

    public List<string> ShownInFolder { get; } = [];

    public bool TryOpenUri(Uri uri)
    {
        OpenedUris.Add(uri);
        return AcceptsUris;
    }

    public void ShowInFolder(string path) => ShownInFolder.Add(path);

    public void OpenDefaultAppsSettings()
    {
    }
}

/// <summary>Records every open request a tab or window raises, from any thread.</summary>
internal sealed class OpenRequestLog
{
    private readonly Lock gate = new();
    private readonly List<OpenRequest> requests = [];

    public IReadOnlyList<OpenRequest> Requests
    {
        get
        {
            lock (gate)
            {
                return requests.ToArray();
            }
        }
    }

    public void Record(object? sender, IReadOnlyList<string> paths)
    {
        lock (gate)
        {
            requests.Add(new OpenRequest(sender, paths));
        }
    }

    public void AssertSingle(object sender, IReadOnlyList<string> paths)
    {
        var request = Assert.Single(Requests);
        Assert.Same(sender, request.Sender);
        Assert.Equal(paths, request.Paths);
    }
}

internal sealed record OpenRequest(object? Sender, IReadOnlyList<string> Paths);

internal sealed class InMemorySettingsStore(AppSettings initial) : ISettingsStore
{
    public AppSettings? Saved { get; private set; }

    public AppSettings Load() => initial;

    public void Save(AppSettings settings) => Saved = settings;
}

/// <summary>Builds a MainViewModel over fakes and a temporary folder of real Markdown files.</summary>
internal sealed class MainViewModelHarness : IDisposable
{
    public MainViewModelHarness()
        : this(new AppSettings())
    {
    }

    public MainViewModelHarness(AppSettings initial)
        : this(initial, new FakeUiDispatcher())
    {
    }

    public MainViewModelHarness(AppSettings initial, IUiDispatcher dispatcher)
        : this(initial, dispatcher, new MarkdownDocumentRenderer())
    {
    }

    public MainViewModelHarness(AppSettings initial, IUiDispatcher dispatcher, IMarkdownDocumentRenderer renderer)
        : this(initial, dispatcher, renderer, MainWindowedLoadPolicy.Default)
    {
    }

    public MainViewModelHarness(AppSettings initial, IUiDispatcher dispatcher, IMarkdownDocumentRenderer renderer, MainWindowedLoadPolicy policy)
    {
        Dispatcher = dispatcher;
        Folder = Directory.CreateTempSubdirectory("cMdViewerTests").FullName;
        Settings = new SettingsService(new InMemorySettingsStore(initial));
        ViewModel = new MainViewModel(
            Settings,
            Reader,
            renderer,
            Surface,
            Theme,
            Dialogs,
            Windows,
            Launcher,
            History,
            dispatcher,
            Files,
            policy,
            Editing.Services,
            Images);
        ViewModel.Initialize();
    }

    public string Folder { get; }

    public SettingsService Settings { get; }

    public FakeDocumentReader Reader { get; } = new();

    public FakeMarkdownSurface Surface { get; } = new();

    public FakeThemeService Theme { get; } = new();

    public FakeFileDialogService Dialogs { get; } = new();

    public FakeWindowService Windows { get; } = new();

    public FakeExternalLauncher Launcher { get; } = new();

    public DocumentHistory History { get; } = new();

    public IUiDispatcher Dispatcher { get; }

    public FakeFileProbe Files { get; } = new();

    public MainEditHarness Editing { get; } = new();

    public FakeImageSaveService Images { get; } = new();

    public FakeMarkdownEditorFactory Editors => Editing.Editors;

    public FakeUnsavedChangesPrompt Prompt => Editing.Prompt;

    /// <summary>The fake dispatcher every harness built without a real one uses.</summary>
    public FakeUiDispatcher Ui => (FakeUiDispatcher)Dispatcher;

    public MainViewModel ViewModel { get; }

    public string WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(Folder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        ViewModel.Dispose();
        Settings.Dispose();
        Directory.Delete(Folder, true);
    }
}
