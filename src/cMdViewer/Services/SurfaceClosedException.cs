namespace cMdViewer.Services;

/// <summary>The browser process behind the reading surface is gone, so nothing can be shown until the app restarts.</summary>
public sealed class SurfaceClosedException : InvalidOperationException
{
    public SurfaceClosedException(string kind)
        : base($"The reading view closed ({kind}).")
    {
        Kind = kind;
    }

    public string Kind { get; }
}
