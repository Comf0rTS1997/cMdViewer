using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.Tests;

/// <summary>Answers the print confirmation from the test and records each time it was asked.</summary>
internal sealed class FakeMainPrintConfirmation : IMainPrintConfirmation
{
    public bool Answer { get; set; } = true;

    public List<string> Asked { get; } = [];

    public List<Window?> Owners { get; } = [];

    public bool Confirm(Window? owner, string documentPath)
    {
        Asked.Add(documentPath);
        Owners.Add(owner);
        return Answer;
    }
}

/// <summary>Builds a print view model over fakes and a temporary folder of real Markdown files.</summary>
internal sealed class MainPrintHarness : IDisposable
{
    public MainPrintHarness()
        : this(new AppSettings())
    {
    }

    public MainPrintHarness(AppSettings initial)
        : this(initial, surface => surface)
    {
    }

    /// <summary>The view model sees the wrapper while the test keeps driving and reading the fake behind it.</summary>
    public MainPrintHarness(AppSettings initial, Func<FakeMarkdownSurface, IMarkdownSurface> wrap)
    {
        Folder = Directory.CreateTempSubdirectory("cMdViewerPrintTests").FullName;
        Settings = new SettingsService(new InMemorySettingsStore(initial));
        ViewModel = new MainPrintViewModel(Settings, Reader, Renderer, wrap(Surface), Theme);
    }

    public string Folder { get; }

    public SettingsService Settings { get; }

    public FakeDocumentReader Reader { get; } = new();

    public ObservedDocumentRenderer Renderer { get; } = new();

    public FakeMarkdownSurface Surface { get; } = new();

    public FakeThemeService Theme { get; } = new();

    public MainPrintViewModel ViewModel { get; }

    public string WriteFile(string name, string content)
    {
        var path = Path.Combine(Folder, name);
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

/// <summary>Synthetic Markdown of a known shape, so a test can name the first and last thing the page must end up holding.</summary>
internal static class MainPrintDocuments
{
    private const string BodyWord = "lorem ";

    /// <summary>The id of a part's heading, as the renderer slugs "Part N".</summary>
    public static string HeadingId(int part) => $"part-{part}";

    /// <summary>One heading and one paragraph of about <paramref name="paragraphChars"/> characters per part, so it streams as many sections.</summary>
    public static string Parts(int parts, int paragraphChars)
    {
        var body = string.Concat(Enumerable.Repeat(BodyWord, paragraphChars / BodyWord.Length));
        var text = new StringBuilder();
        for (var part = 0; part < parts; part++)
        {
            text.Append("## Part ").Append(part).Append("\n\n").Append(body).Append(" end").Append(part).Append("\n\n");
        }

        return text.ToString();
    }
}

/// <summary>A surface whose print runs the given preparation with the wait it was asked for and then only counts, so no test opens a print dialog.</summary>
internal sealed class MainPrintSurfaceSpy(IMarkdownSurface inner, Func<TimeSpan, Task<bool>> prepare) : IMarkdownSurface
{
    public event EventHandler<string?>? ActiveHeadingChanged
    {
        add => inner.ActiveHeadingChanged += value;
        remove => inner.ActiveHeadingChanged -= value;
    }

    public event EventHandler<int>? ZoomStepRequested
    {
        add => inner.ZoomStepRequested += value;
        remove => inner.ZoomStepRequested -= value;
    }

    public event EventHandler<string>? ShortcutInvoked
    {
        add => inner.ShortcutInvoked += value;
        remove => inner.ShortcutInvoked -= value;
    }

    public event EventHandler<string>? LinkActivated
    {
        add => inner.LinkActivated += value;
        remove => inner.LinkActivated -= value;
    }

    public event EventHandler<IReadOnlyList<string>>? FilesDropped
    {
        add => inner.FilesDropped += value;
        remove => inner.FilesDropped -= value;
    }

    public event EventHandler<string>? ScriptFailed
    {
        add => inner.ScriptFailed += value;
        remove => inner.ScriptFailed -= value;
    }

    public event EventHandler<ImageSaveRequest>? ImageSaveRequested
    {
        add => inner.ImageSaveRequested += value;
        remove => inner.ImageSaveRequested -= value;
    }

    public event EventHandler<FindState>? FindStateChanged
    {
        add => inner.FindStateChanged += value;
        remove => inner.FindStateChanged -= value;
    }

    public event EventHandler<SurfaceProcessFailure>? ProcessFailed
    {
        add => inner.ProcessFailed += value;
        remove => inner.ProcessFailed -= value;
    }

    public event EventHandler<ChunkRequest>? ChunksRequested
    {
        add => inner.ChunksRequested += value;
        remove => inner.ChunksRequested -= value;
    }

    public event EventHandler<ChunkRelease>? ChunksReleased
    {
        add => inner.ChunksReleased += value;
        remove => inner.ChunksReleased -= value;
    }

    public event EventHandler<AnchorRequest>? AnchorMissing
    {
        add => inner.AnchorMissing += value;
        remove => inner.AnchorMissing -= value;
    }

    public event EventHandler<ChunkFindCount>? ChunkFindCountReported
    {
        add => inner.ChunkFindCountReported += value;
        remove => inner.ChunkFindCountReported -= value;
    }

    public int PrintCalls { get; private set; }

    /// <summary>Whether the page confirmed that every lazy block was rendered before the surface's own deadline.</summary>
    public bool? PreparationConfirmed { get; private set; }

    public TimeSpan PreparationTime { get; private set; }

    /// <summary>The wait the print asked the surface for.</summary>
    public TimeSpan? PreparationTimeout { get; private set; }

    public int CurrentGeneration => inner.CurrentGeneration;

    public double ZoomFactor
    {
        get => inner.ZoomFactor;
        set => inner.ZoomFactor = value;
    }

    public void ApplyAppearance(SurfaceAppearance appearance) => inner.ApplyAppearance(appearance);

    public Task ShowDocumentAsync(
        string documentPath,
        bool keepPosition,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken) =>
        inner.ShowDocumentAsync(documentPath, keepPosition, sections, sectionShown, cancellationToken);

    public Task RefreshDocumentAsync(
        string documentPath,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken) =>
        inner.RefreshDocumentAsync(documentPath, sections, sectionShown, cancellationToken);

    public void ScrollBetweenHeadings(string? fromId, string? toId, double fraction) => inner.ScrollBetweenHeadings(fromId, toId, fraction);

    public Task BeginWindowedDocumentAsync(string documentPath, bool keepPosition, WindowedDocumentLayout layout, CancellationToken cancellationToken) =>
        inner.BeginWindowedDocumentAsync(documentPath, keepPosition, layout, cancellationToken);

    public void ShowChunk(int generation, int index, string html) => inner.ShowChunk(generation, index, html);

    public void ScrollToChunkHeading(int generation, int chunk, string id) => inner.ScrollToChunkHeading(generation, chunk, id);

    public void HighlightFind(int generation, string term, int? activeChunk, int? activeOrdinal) =>
        inner.HighlightFind(generation, term, activeChunk, activeOrdinal);

    public void ClearFindHighlight(int generation) => inner.ClearFindHighlight(generation);

    public void ScrollToHeading(string id) => inner.ScrollToHeading(id);

    public Task FindAsync(string term) => inner.FindAsync(term);

    public void FindNext() => inner.FindNext();

    public void FindPrevious() => inner.FindPrevious();

    public void StopFind() => inner.StopFind();

    public Task PrintAsync() => throw new NotSupportedException("The print window must wait for the page with a timeout of its own.");

    public async Task<bool> PrintAsync(TimeSpan preparationTimeout)
    {
        PreparationTimeout = preparationTimeout;
        var started = Stopwatch.GetTimestamp();
        var isPrepared = await prepare(preparationTimeout);
        PreparationConfirmed = isPrepared;
        PreparationTime = Stopwatch.GetElapsedTime(started);
        PrintCalls++;
        return isPrepared;
    }

    public void Focus() => inner.Focus();
}

/// <summary>Records each print surface spy weakly, so a lifetime test can still prove the spy is released.</summary>
internal sealed class MainPrintSpies
{
    private readonly List<WeakReference<MainPrintSurfaceSpy>> created = [];

    /// <summary>Every spy still alive, oldest first.</summary>
    public IReadOnlyList<MainPrintSurfaceSpy> Alive =>
        [.. created.Select(reference => reference.TryGetTarget(out var spy) ? spy : null).OfType<MainPrintSurfaceSpy>()];

    public MainPrintSurfaceSpy Record(MainPrintSurfaceSpy spy)
    {
        created.Add(new WeakReference<MainPrintSurfaceSpy>(spy));
        return spy;
    }
}

/// <summary>The real composition with settings, registry and the WebView2 profile moved under a test folder and every print surface wrapped by a spy.</summary>
internal static class MainPrintComposition
{
    private const string SandboxParent = @"Software\cMdViewerTests";
    private const string ExecutablePath = @"C:\Tools\cMdViewer\cMdViewer.exe";
    private const string IconPath = @"C:\Tools\cMdViewer\Assets\MarkdownFile.ico";
    private const string SettingsFileName = "settings.json";
    private const string WebViewFolderName = "WebView2";

    /// <summary>The spies are recorded as the print scopes create them, so a test can read what each print asked for.</summary>
    public static ServiceProvider Build(string folder, LifetimeSurfaces surfaces, IDocumentReader reader, MainPrintSpies spies)
    {
        var services = AppComposition.CreateServices();
        var sandboxRoot = $@"{SandboxParent}\{Guid.NewGuid():N}";
        var locations = new FileAssociationLocations($@"{sandboxRoot}\Classes", $@"{sandboxRoot}\Capabilities", $@"{sandboxRoot}\RegisteredApplications");

        // Later registrations win: machine-bound services move into throw-away locations and the print never opens a dialog.
        services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(Path.Combine(folder, SettingsFileName)));
        services.AddSingleton<IFileAssociationService>(_ => new FileAssociationService(locations, ExecutablePath, IconPath, () => { }));
        services.AddSingleton(_ => new MarkdownSurfaceEnvironment(Path.Combine(folder, WebViewFolderName)));
        services.AddSingleton(reader);
        services.AddScoped(provider => surfaces.Record(ActivatorUtilities.CreateInstance<MarkdownSurface>(provider)));
        services.AddScoped<IMarkdownSurface>(provider =>
        {
            var real = provider.GetRequiredService<MarkdownSurface>();
            return spies.Record(new MainPrintSurfaceSpy(real, real.PreparePrintAsync));
        });
        services.AddSingleton<IMainWindowFactory, UnshownMainWindowFactory>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
