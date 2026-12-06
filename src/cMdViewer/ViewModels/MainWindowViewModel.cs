using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

/// <summary>One main window: its document tabs, the selected one and the window's remembered size.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const string CloseTabShortcut = "closeTab";
    private const string NextTabShortcut = "nextTab";
    private const string PreviousTabShortcut = "previousTab";
    private const int NextStep = 1;
    private const int PreviousStep = -1;
    private const int NotFound = -1;

    private readonly IMainTabFactory tabFactory;
    private readonly ISettingsService settings;
    private readonly IUiDispatcher ui;
    private readonly Dictionary<string, ICommand> shortcuts;
    private bool isDisposed;

    public MainWindowViewModel(IMainTabFactory tabFactory, ISettingsService settings, IUiDispatcher ui)
    {
        this.tabFactory = tabFactory;
        this.settings = settings;
        this.ui = ui;
        shortcuts = new Dictionary<string, ICommand>(StringComparer.Ordinal)
        {
            [CloseTabShortcut] = CloseTabCommand,
            [NextTabShortcut] = NextTabCommand,
            [PreviousTabShortcut] = PreviousTabCommand,
        };

        var current = settings.Current;
        WindowWidth = current.WindowWidth;
        WindowHeight = current.WindowHeight;
        IsWindowMaximized = current.IsMaximized;
        Tabs.CollectionChanged += OnTabsChanged;
        settings.Changed += OnSettingsChanged;
        AddTab();
    }

    /// <summary>Re-raises a tab's request with this window as the sender, so the request knows where the user acted.</summary>
    public event EventHandler<IReadOnlyList<string>>? OpenRequested;

    /// <summary>Asks the view to bring this window to the front.</summary>
    public event EventHandler? ActivationRequested;

    /// <summary>Raised when the view reports that this window became the active one.</summary>
    public event EventHandler? Activated;

    /// <summary>Asks the view to close this window, because its last tab was closed.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Raised from <see cref="Dispose"/>, once every tab is disposed.</summary>
    public event EventHandler? Closed;

    public ObservableCollection<MainTab> Tabs { get; } = [];

    [ObservableProperty]
    public partial MainTab? SelectedTab { get; set; }

    public bool ShowTabs => Tabs.Count > 1 || settings.Current.OpenMode == OpenMode.NewTab;

    public bool HasEmptySelectedTab => SelectedTab?.Document.IsEmpty == true;

    public bool HasUnsavedChanges => Tabs.Any(tab => tab.Document.HasUnsavedChanges);

    [ObservableProperty]
    public partial double WindowWidth { get; set; }

    [ObservableProperty]
    public partial double WindowHeight { get; set; }

    [ObservableProperty]
    public partial bool IsWindowMaximized { get; set; }

    public void RememberWindowState(double width, double height, bool isMaximized)
    {
        WindowWidth = width;
        WindowHeight = height;
        IsWindowMaximized = isMaximized;
        settings.Update(current => current with { WindowWidth = width, WindowHeight = height, IsMaximized = isMaximized });
    }

    public MainTab AddTab()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        var tab = tabFactory.Create();
        tab.Document.OpenRequested += OnDocumentOpenRequested;
        tab.Document.WindowShortcutInvoked += OnWindowShortcutInvoked;
        Tabs.Add(tab);
        SelectedTab = tab;
        return tab;
    }

    /// <summary>Loads into the selected tab when it is empty, else into a new tab.</summary>
    public Task OpenAsync(string path)
    {
        var tab = SelectedTab is { Document.IsEmpty: true } selected ? selected : AddTab();
        return tab.Document.OpenPathAsync(path);
    }

    /// <summary>Selects the tab that shows or loads the document, when there is one.</summary>
    public bool TrySelect(string path)
    {
        var tab = Tabs.FirstOrDefault(candidate => candidate.Document.Shows(path));
        if (tab is null)
        {
            return false;
        }

        SelectedTab = tab;
        return true;
    }

    public void Activate() => ActivationRequested?.Invoke(this, EventArgs.Empty);

    public void NotifyActivated() => Activated?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        settings.Changed -= OnSettingsChanged;
        foreach (var tab in Tabs)
        {
            Release(tab);
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A selector briefly pushes null while its items change; the window keeps showing the tab it had.</summary>
    partial void OnSelectedTabChanged(MainTab? oldValue, MainTab? newValue)
    {
        if (newValue is null && oldValue is not null && Tabs.Contains(oldValue))
        {
            SelectedTab = oldValue;
            return;
        }

        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }
    }

    /// <summary>Resolves the unsaved edits of every tab, showing each one that has some; false when the user cancelled, which keeps the window open.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        foreach (var tab in Tabs.ToArray())
        {
            if (!tab.Document.HasUnsavedChanges)
            {
                continue;
            }

            SelectedTab = tab;
            if (!await tab.Document.ConfirmCloseAsync())
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Closes the given tab, or the selected one when none is given; the last tab closes the window instead.</summary>
    [RelayCommand]
    private void CloseTab(MainTab? tab)
    {
        var target = tab ?? SelectedTab;
        if (target is { Document.HasUnsavedChanges: true })
        {
            // The tab stays until the user has said what happens to its edits.
            _ = CloseAfterConfirmAsync(target);
            return;
        }

        Close(target);
    }

    private async Task CloseAfterConfirmAsync(MainTab target)
    {
        SelectedTab = target;
        if (await target.Document.ConfirmCloseAsync() && !isDisposed && Tabs.Contains(target))
        {
            Close(target);
        }
    }

    private void Close(MainTab? tab)
    {
        var index = IndexOf(tab ?? SelectedTab);
        if (index == NotFound)
        {
            return;
        }

        if (Tabs.Count == 1)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        // The neighbour is selected first, so the view never sees the window without a selected tab.
        var closing = Tabs[index];
        if (ReferenceEquals(closing, SelectedTab))
        {
            SelectedTab = Tabs[index + NextStep < Tabs.Count ? index + NextStep : index + PreviousStep];
        }

        Tabs.RemoveAt(index);
        Release(closing);
    }

    [RelayCommand]
    private void NextTab() => SelectByStep(NextStep);

    [RelayCommand]
    private void PreviousTab() => SelectByStep(PreviousStep);

    private void SelectByStep(int step)
    {
        var index = IndexOf(SelectedTab);
        if (index == NotFound)
        {
            return;
        }

        SelectedTab = Tabs[(index + step + Tabs.Count) % Tabs.Count];
    }

    private int IndexOf(MainTab? tab) => tab is null ? NotFound : Tabs.IndexOf(tab);

    private void Release(MainTab tab)
    {
        tab.Document.OpenRequested -= OnDocumentOpenRequested;
        tab.Document.WindowShortcutInvoked -= OnWindowShortcutInvoked;
        tab.Dispose();
    }

    private void OnDocumentOpenRequested(object? sender, IReadOnlyList<string> paths) => OpenRequested?.Invoke(this, paths);

    /// <summary>The page callback that forwarded the shortcut must return before its tab's WebView2 is hidden or disposed.</summary>
    private async void OnWindowShortcutInvoked(object? sender, string name)
    {
        if (!shortcuts.TryGetValue(name, out var command))
        {
            return;
        }

        await ui.YieldAsync();
        if (isDisposed || !command.CanExecute(null))
        {
            return;
        }

        command.Execute(null);
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(ShowTabs));

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e) => ui.Run(() => ApplySettingsChange(e.Previous, e.Current));

    private void ApplySettingsChange(AppSettings previous, AppSettings current)
    {
        if (previous.OpenMode == current.OpenMode)
        {
            return;
        }

        OnPropertyChanged(nameof(ShowTabs));
    }
}
