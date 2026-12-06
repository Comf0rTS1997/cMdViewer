using CommunityToolkit.Mvvm.ComponentModel;

namespace cMdViewer.ViewModels;

/// <summary>One document tab of a main window: its view model, its view and the scope that owns both.</summary>
public sealed partial class MainTab : ObservableObject, IDisposable
{
    private readonly IDisposable lifetime;

    public MainTab(MainViewModel document, object view, IDisposable lifetime)
    {
        Document = document;
        View = view;
        this.lifetime = lifetime;
    }

    public MainViewModel Document { get; }

    /// <summary>Kept alive while the tab is open, because recreating it would restart its WebView2.</summary>
    public object View { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public void Dispose() => lifetime.Dispose();
}
