using cMdViewer.Core.Documents;

namespace cMdViewer.Core.Editing;

/// <summary>The text editor beside the reading view, kept free of UI types so the editor assembly only loads when a tab starts editing.</summary>
public interface IMarkdownEditor : IDisposable
{
    /// <summary>The UI element to show; the host places it in the window and never looks inside it.</summary>
    object View { get; }

    /// <summary>True while the text differs from what was last loaded or saved.</summary>
    bool IsModified { get; }

    /// <summary>Counts up with every change of the text, so a save can tell whether anything was typed while it ran.</summary>
    long Revision { get; }

    int Length { get; }

    int LineCount { get; }

    bool ShowLineNumbers { get; set; }

    /// <summary>Zero-based line at the top of the editor's viewport.</summary>
    int FirstVisibleLine { get; }

    /// <summary>Raised after every change of the text, including a <see cref="ReplaceText"/>.</summary>
    event EventHandler? TextChanged;

    event EventHandler? ModifiedChanged;

    event EventHandler? FirstVisibleLineChanged;

    /// <summary>Raised with +1 or -1 for each Ctrl+wheel step.</summary>
    event EventHandler<int>? ZoomStepRequested;

    /// <summary>Raised with the paths of files dropped on the editor, which opens them instead of taking them as text.</summary>
    event EventHandler<IReadOnlyList<string>>? FilesDropped;

    /// <summary>Takes the text as the unmodified document; building it may run off the UI thread.</summary>
    Task LoadAsync(string text, CancellationToken cancellationToken);

    /// <summary>Replaces the text with what is on disk now, as the unmodified document, forgetting the undo history.</summary>
    void ReplaceText(string text);

    /// <summary>A frozen copy of the text; cheap to take, and any thread may read it.</summary>
    IDocumentText CreateSnapshot();

    /// <summary>Treats the text as it is now as the saved document.</summary>
    void MarkSaved();

    void ApplyAppearance(EditorAppearance appearance);

    void ScrollToLine(int line);

    /// <summary>Marks every occurrence of the term in the lines on screen, ignoring case; an empty term removes the marks.</summary>
    void SetSearchTerm(string term);

    void Focus();
}
