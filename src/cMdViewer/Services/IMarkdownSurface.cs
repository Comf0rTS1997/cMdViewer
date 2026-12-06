using cMdViewer.Core.Rendering;

namespace cMdViewer.Services;

/// <summary>The reading surface the view model drives, kept free of WebView2 types.</summary>
public interface IMarkdownSurface
{
    event EventHandler<string?>? ActiveHeadingChanged;

    /// <summary>Raised with +1 or -1 for each Ctrl+wheel step.</summary>
    event EventHandler<int>? ZoomStepRequested;

    event EventHandler<string>? ShortcutInvoked;

    event EventHandler<string>? LinkActivated;

    event EventHandler<IReadOnlyList<string>>? FilesDropped;

    event EventHandler<string>? ScriptFailed;

    event EventHandler<FindState>? FindStateChanged;

    /// <summary>The reader picked "Save as" over a diagram or an image in the page.</summary>
    event EventHandler<ImageSaveRequest>? ImageSaveRequested;

    event EventHandler<SurfaceProcessFailure>? ProcessFailed;

    /// <summary>The page of a windowed document asks for chunks it has not got, most important first.</summary>
    event EventHandler<ChunkRequest>? ChunksRequested;

    /// <summary>The page dropped chunks from its window.</summary>
    event EventHandler<ChunkRelease>? ChunksReleased;

    /// <summary>A link points at an id the page does not have, because its chunk is not loaded.</summary>
    event EventHandler<AnchorRequest>? AnchorMissing;

    /// <summary>The page counted the matches of the current find in a chunk it holds, which is exact where the host's index only estimates.</summary>
    event EventHandler<ChunkFindCount>? ChunkFindCountReported;

    /// <summary>Generation of the load in progress, 0 before the first; it is known as soon as a load starts, so replies can carry it.</summary>
    int CurrentGeneration { get; }

    double ZoomFactor { get; set; }

    void ApplyAppearance(SurfaceAppearance appearance);

    Task ShowDocumentAsync(
        string documentPath,
        bool keepPosition,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken);

    /// <summary>Shows the new text of the document that is already shown, keeping the page's sections that did not change and the reader's place; for live edits.</summary>
    Task RefreshDocumentAsync(
        string documentPath,
        IAsyncEnumerable<MarkdownSection> sections,
        Action<MarkdownSection> sectionShown,
        CancellationToken cancellationToken);

    /// <summary>Starts a windowed document; completes when the page has the first chunks in place.</summary>
    Task BeginWindowedDocumentAsync(string documentPath, bool keepPosition, WindowedDocumentLayout layout, CancellationToken cancellationToken);

    /// <summary>Posts the rendered HTML of one chunk; ignored when the load it belongs to is no longer current.</summary>
    void ShowChunk(int generation, int index, string html);

    /// <summary>Brings the heading into view, loading its chunk first when the page does not have it; ignored for a load that is no longer current.</summary>
    void ScrollToChunkHeading(int generation, int chunk, string id);

    /// <summary>Highlights the term in every loaded chunk and, when a chunk is given, brings its ordinal-th match (zero-based) into view, loading the chunk first.</summary>
    void HighlightFind(int generation, string term, int? activeChunk, int? activeOrdinal);

    /// <summary>Removes the find highlights.</summary>
    void ClearFindHighlight(int generation);

    void ScrollToHeading(string id);

    /// <summary>Scrolls to the point the fraction (0 to 1) marks between two headings; a missing id stands for the top or the end of the document.</summary>
    void ScrollBetweenHeadings(string? fromId, string? toId, double fraction);

    Task FindAsync(string term);

    void FindNext();

    void FindPrevious();

    void StopFind();

    /// <summary>Lets the page finish its lazy diagrams, math and highlighting, then opens the print dialog.</summary>
    Task PrintAsync();

    /// <summary>Like <see cref="PrintAsync()"/> but waits up to the given time for the page; true when it confirmed in time, false when the dialog opened without it.</summary>
    Task<bool> PrintAsync(TimeSpan preparationTimeout);

    void Focus();
}
