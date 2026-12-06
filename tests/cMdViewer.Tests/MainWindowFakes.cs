using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

/// <summary>Builds tabs the way a tab scope does: a real view model with its own surface and history over shared fakes and settings.</summary>
internal sealed class FakeMainTabFactory(ISettingsService settings, IUiDispatcher ui) : IMainTabFactory
{
    private readonly List<MainViewModel> created = [];
    private readonly List<MainViewModel> disposed = [];
    private readonly Dictionary<MainViewModel, FakeMarkdownSurface> surfaces = [];

    public FakeDocumentReader Reader { get; } = new();

    public FakeThemeService Theme { get; } = new();

    public FakeFileDialogService Dialogs { get; } = new();

    public FakeWindowService Windows { get; } = new();

    public FakeExternalLauncher Launcher { get; } = new();

    public FakeFileProbe Files { get; } = new();

    public MainEditHarness Editing { get; } = new();

    public IReadOnlyList<MainViewModel> Created => created;

    /// <summary>Every view model whose tab was disposed, in order, once per disposal.</summary>
    public IReadOnlyList<MainViewModel> Disposed => disposed;

    public MainTab Create()
    {
        var surface = new FakeMarkdownSurface();
        var document = new MainViewModel(
            settings,
            Reader,
            new MarkdownDocumentRenderer(),
            surface,
            Theme,
            Dialogs,
            Windows,
            Launcher,
            new DocumentHistory(),
            ui,
            Files,
            MainWindowedLoadPolicy.Default,
            Editing.Services,
            new FakeImageSaveService());
        document.Initialize();
        created.Add(document);
        surfaces.Add(document, surface);
        return new MainTab(document, new object(), new FakeTabLifetime(document, disposed));
    }

    public FakeMarkdownSurface SurfaceOf(MainTab tab) => surfaces[tab.Document];

    /// <summary>Disposes every view model still alive, so no file watcher outlives the test folder.</summary>
    public void DisposeAll()
    {
        foreach (var document in created)
        {
            document.Dispose();
        }
    }
}

/// <summary>Stands for a tab scope: disposing it disposes the view model and records that it happened.</summary>
internal sealed class FakeTabLifetime(MainViewModel document, List<MainViewModel> disposed) : IDisposable
{
    public void Dispose()
    {
        document.Dispose();
        disposed.Add(document);
    }
}

/// <summary>Creates window view models in place of shown windows and records each cascade origin and front request.</summary>
internal sealed class FakeMainWindowFactory(IMainTabFactory tabs, ISettingsService settings, IUiDispatcher ui) : IMainWindowFactory
{
    private readonly List<MainWindowViewModel> created = [];
    private readonly List<MainWindowViewModel?> cascadeOrigins = [];
    private readonly List<MainWindowViewModel> activations = [];

    public IReadOnlyList<MainWindowViewModel> Created => created;

    public IReadOnlyList<MainWindowViewModel?> CascadeOrigins => cascadeOrigins;

    /// <summary>Every window that asked its view to come to the front, in order.</summary>
    public IReadOnlyList<MainWindowViewModel> Activations => activations;

    public MainWindowViewModel Create(MainWindowViewModel? cascadeFrom)
    {
        var window = new MainWindowViewModel(tabs, settings, ui);
        window.ActivationRequested += (_, _) => activations.Add(window);
        cascadeOrigins.Add(cascadeFrom);
        created.Add(window);
        return window;
    }
}

/// <summary>Builds window view models and the window manager over fake tabs sharing one settings service and a folder of real files.</summary>
internal sealed class MainWindowHarness : IDisposable
{
    public MainWindowHarness(AppSettings initial)
        : this(initial, new FakeUiDispatcher())
    {
    }

    public MainWindowHarness(AppSettings initial, IUiDispatcher dispatcher)
    {
        Dispatcher = dispatcher;
        Folder = Directory.CreateTempSubdirectory("cMdViewerTests").FullName;
        Settings = new SettingsService(new InMemorySettingsStore(initial));
        Tabs = new FakeMainTabFactory(Settings, dispatcher);
        WindowFactory = new FakeMainWindowFactory(Tabs, Settings, dispatcher);
    }

    public string Folder { get; }

    public SettingsService Settings { get; }

    public IUiDispatcher Dispatcher { get; }

    /// <summary>The fake dispatcher every harness built without a real one uses.</summary>
    public FakeUiDispatcher Ui => (FakeUiDispatcher)Dispatcher;

    public FakeMainTabFactory Tabs { get; }

    public FakeMainWindowFactory WindowFactory { get; }

    public MainWindowViewModel CreateWindow() => new(Tabs, Settings, Dispatcher);

    public MainWindowManager CreateManager() => new(Settings, WindowFactory);

    public string WriteFile(string name, string content)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        Tabs.DisposeAll();
        Settings.Dispose();
        Directory.Delete(Folder, true);
    }
}
