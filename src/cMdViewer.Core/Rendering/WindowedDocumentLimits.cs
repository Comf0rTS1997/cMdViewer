namespace cMdViewer.Core.Rendering;

/// <summary>Size limits of windowed loading, shared by the host and the page so they never disagree.</summary>
public static class WindowedDocumentLimits
{
    /// <summary>Documents with more characters than this are loaded a window at a time.</summary>
    public const int ThresholdChars = 50 * 1024 * 1024;

    /// <summary>The most source characters of chunks the page keeps loaded at once.</summary>
    public const int LiveBudgetChars = 50 * 1024 * 1024;
}
