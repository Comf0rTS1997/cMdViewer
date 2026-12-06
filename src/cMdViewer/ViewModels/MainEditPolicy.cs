namespace cMdViewer.ViewModels;

/// <summary>How long the live preview waits after typing, which grows with the document, and how long scrolling waits to move it; tests shorten them.</summary>
public sealed record MainEditPolicy(TimeSpan PreviewDelayFloor, TimeSpan PreviewDelayCeiling, int CharsPerExtraMillisecond, TimeSpan ScrollSyncDelay)
{
    public static MainEditPolicy Default { get; } = new(
        TimeSpan.FromMilliseconds(120),
        TimeSpan.FromMilliseconds(1500),
        2000,
        TimeSpan.FromMilliseconds(40));

    /// <summary>A small document follows the keys almost at once; a large one is only rendered when typing pauses.</summary>
    public TimeSpan PreviewDelayFor(int length)
    {
        var delay = PreviewDelayFloor + TimeSpan.FromMilliseconds((double)length / CharsPerExtraMillisecond);
        return delay < PreviewDelayCeiling ? delay : PreviewDelayCeiling;
    }
}
