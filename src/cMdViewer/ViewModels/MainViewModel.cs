using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace cMdViewer.ViewModels;

/// <summary>State and behaviour of one document tab: loading, navigation, outline, zoom, find and theme.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const string TitleSeparator = " - ";
    private const string NewTabTitle = "New tab";
    private const string LoadingDescription = "Loading document";
    private const string IndexingDescription = "Indexing document for search";

    private readonly ISettingsService settings;
    private readonly IDocumentReader reader;
    private readonly IMarkdownDocumentRenderer renderer;
    private readonly IMarkdownSurface surface;
    private readonly IThemeService theme;
    private readonly IFileDialogService dialogs;
    private readonly IWindowService windows;
    private readonly IExternalLauncher launcher;
    private readonly DocumentHistory history;
    private readonly IUiDispatcher ui;
    private readonly IFileProbe files;
    private readonly MainWindowedLoadPolicy windowedPolicy;
    private readonly MainEditServices editing;
    private readonly IImageSaveService images;
    private readonly Dictionary<string, ICommand> shortcuts;
    private bool isInitialized;
    private bool isDisposed;

    public MainViewModel(
        ISettingsService settings,
        IDocumentReader reader,
        IMarkdownDocumentRenderer renderer,
        IMarkdownSurface surface,
        IThemeService theme,
        IFileDialogService dialogs,
        IWindowService windows,
        IExternalLauncher launcher,
        DocumentHistory history,
        IUiDispatcher ui,
        IFileProbe files,
        MainWindowedLoadPolicy windowedPolicy,
        MainEditServices editing,
        IImageSaveService images)
    {
        this.settings = settings;
        this.reader = reader;
        this.renderer = renderer;
        this.surface = surface;
        this.theme = theme;
        this.dialogs = dialogs;
        this.windows = windows;
        this.launcher = launcher;
        this.history = history;
        this.ui = ui;
        this.files = files;
        this.windowedPolicy = windowedPolicy;
        this.editing = editing;
        this.images = images;
        shortcuts = CreateShortcuts();

        var current = settings.Current;
        ShowOutline = current.ShowOutline;
        ZoomPercent = current.ZoomPercent;
        RecentFiles = ToRecentItems(current.RecentFiles);
        IsRecentFilesEnabled = current.RecentFilesEnabled;
        RefreshThemeDisplay(current.Theme);
    }

    public string WindowTitle => DocumentPath is null ? AppIdentity.Name : $"{DocumentName}{TitleSeparator}{AppIdentity.Name}";

    public string DocumentTitle => DocumentPath is null ? NewTabTitle : DocumentName;

    private string DocumentName => Path.GetFileName(DocumentPath) + (IsDirty ? DirtyMarker : string.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(DocumentTitle))]
    [NotifyPropertyChangedFor(nameof(HasDocument))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleEditCommand))]
    public partial string? DocumentPath { get; private set; }

    public bool HasDocument => DocumentPath is not null;

    /// <summary>True while the tab neither shows nor loads a document, so an open may reuse it.</summary>
    public bool IsEmpty => !HasDocument && !IsLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsProgressVisible))]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    [NotifyPropertyChangedFor(nameof(ProgressDescription))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    public partial double LoadProgress { get; private set; }

    /// <summary>True while the document is shown a window at a time, because it is too large to hold in the page whole.</summary>
    [ObservableProperty]
    public partial bool IsWindowed { get; private set; }

    /// <summary>True while a large document is being indexed in the background so find can cover all of it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressVisible))]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    [NotifyPropertyChangedFor(nameof(ProgressDescription))]
    public partial bool IsIndexing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    public partial double IndexProgress { get; private set; }

    [ObservableProperty]
    public partial string IndexStatusText { get; private set; } = string.Empty;

    /// <summary>The bar under the toolbar shows loading first and indexing after it.</summary>
    public bool IsProgressVisible => IsLoading || IsIndexing;

    public double ProgressValue => IsLoading ? LoadProgress : IndexProgress;

    public string ProgressDescription => IsLoading ? LoadingDescription : IndexingDescription;

    [ObservableProperty]
    public partial string StatusDetails { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    public partial int ZoomPercent { get; private set; }

    public string ZoomText => $"{ZoomPercent}%";

    [ObservableProperty]
    public partial bool ShowOutline { get; set; }

    public ObservableCollection<OutlineItem> Outline { get; } = [];

    [ObservableProperty]
    public partial OutlineItem? SelectedHeading { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseFindCommand))]
    public partial bool IsFindOpen { get; set; }

    [ObservableProperty]
    public partial string FindText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FindStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecentFiles))]
    public partial IReadOnlyList<RecentFileItem> RecentFiles { get; private set; } = [];

    public bool HasRecentFiles => IsRecentFilesEnabled && RecentFiles.Count > 0;

    /// <summary>False once the reader turned the recent list off, which hides it from the menu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecentFiles))]
    public partial bool IsRecentFilesEnabled { get; private set; }

    [ObservableProperty]
    public partial SymbolRegular ThemeSymbol { get; private set; }

    [ObservableProperty]
    public partial string ThemeToolTip { get; private set; } = string.Empty;

    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (isInitialized)
        {
            throw new InvalidOperationException("The main view model is already initialized.");
        }

        isInitialized = true;
        ApplyZoom(settings.Current.ZoomPercent);
        PushAppearance();
        SubscribeSurface();
        settings.Changed += OnSettingsChanged;
        theme.Changed += OnThemeChanged;
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        UnsubscribeSurface();
        settings.Changed -= OnSettingsChanged;
        theme.Changed -= OnThemeChanged;
        CancelLoad();
        StopEditing();
        StopWatching();
        ReleaseWindowed();
    }
}
