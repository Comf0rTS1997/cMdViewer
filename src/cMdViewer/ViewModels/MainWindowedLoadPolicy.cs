using cMdViewer.Core.Rendering;

namespace cMdViewer.ViewModels;

/// <summary>When a document is loaded a window at a time, how much of it the page keeps, and how long find waits for typing to pause; tests lower them.</summary>
public sealed record MainWindowedLoadPolicy(int ThresholdChars, int LiveBudgetChars, TimeSpan FindDebounce)
{
    public static readonly TimeSpan DefaultFindDebounce = TimeSpan.FromMilliseconds(250);

    public static MainWindowedLoadPolicy Default { get; } =
        new(WindowedDocumentLimits.ThresholdChars, WindowedDocumentLimits.LiveBudgetChars, DefaultFindDebounce);
}
