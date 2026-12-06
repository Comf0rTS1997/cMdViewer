namespace cMdViewer.Services;

/// <summary>Where the spare browser view that warms up WebView2 at startup is in its short life.</summary>
public enum MarkdownSurfaceSpareState
{
    None,
    Requested,
    Parked,
    Released,
    Failed,
}
