using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

/// <summary>An editor with no window: it holds a string, and a test types into it by assigning the whole text.</summary>
internal sealed class FakeMarkdownEditor : IMarkdownEditor
{
    private string text = string.Empty;
    private bool isModified;
    private int firstVisibleLine;

    public event EventHandler? TextChanged;

    public event EventHandler? ModifiedChanged;

    public event EventHandler? FirstVisibleLineChanged;

    public event EventHandler<int>? ZoomStepRequested;

    public event EventHandler<IReadOnlyList<string>>? FilesDropped;

    public object View { get; } = new();

    public bool IsModified => isModified;

    public long Revision { get; private set; }

    public int Length => text.Length;

    public int LineCount => text.AsSpan().Count('\n') + 1;

    public bool ShowLineNumbers { get; set; }

    public int FirstVisibleLine => firstVisibleLine;

    public string Text => text;

    public bool IsDisposed { get; private set; }

    public int FocusCount { get; private set; }

    public int ReplaceCount { get; private set; }

    public List<EditorAppearance> Appearances { get; } = [];

    public List<int> ScrolledLines { get; } = [];

    public List<string> SearchTerms { get; } = [];

    public bool HasSubscribers =>
        TextChanged is not null || ModifiedChanged is not null || FirstVisibleLineChanged is not null || ZoomStepRequested is not null || FilesDropped is not null;

    public Task LoadAsync(string value, CancellationToken cancellationToken)
    {
        text = value;
        isModified = false;
        Revision++;
        return Task.CompletedTask;
    }

    public void ReplaceText(string value)
    {
        ReplaceCount++;
        text = value;
        Revision++;
        TextChanged?.Invoke(this, EventArgs.Empty);
        SetModified(false);
    }

    public IDocumentText CreateSnapshot() => new StringDocumentText(text);

    public void MarkSaved() => SetModified(false);

    public void ApplyAppearance(EditorAppearance appearance) => Appearances.Add(appearance);

    public void ScrollToLine(int line) => ScrolledLines.Add(line);

    public void SetSearchTerm(string term) => SearchTerms.Add(term);

    public void Focus() => FocusCount++;

    public void Dispose() => IsDisposed = true;

    /// <summary>Stands for the user typing: the text becomes the given one and the editor reports a change.</summary>
    public void Type(string value)
    {
        text = value;
        Revision++;
        TextChanged?.Invoke(this, EventArgs.Empty);
        SetModified(true);
    }

    public void Scroll(int line)
    {
        firstVisibleLine = line;
        FirstVisibleLineChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseZoomStep(int direction) => ZoomStepRequested?.Invoke(this, direction);

    public void RaiseFilesDropped(IReadOnlyList<string> paths) => FilesDropped?.Invoke(this, paths);

    private void SetModified(bool value)
    {
        if (isModified == value)
        {
            return;
        }

        isModified = value;
        ModifiedChanged?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeMarkdownEditorFactory : IMarkdownEditorFactory
{
    public List<FakeMarkdownEditor> Created { get; } = [];

    /// <summary>When set, creating an editor fails, as it would if the editor could not be loaded.</summary>
    public Exception? Failure { get; set; }

    public FakeMarkdownEditor Latest => Created[^1];

    public IMarkdownEditor Create()
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        var editor = new FakeMarkdownEditor();
        Created.Add(editor);
        return editor;
    }
}

internal sealed class FakeUnsavedChangesPrompt : IUnsavedChangesPrompt
{
    public UnsavedChangesChoice Choice { get; set; } = UnsavedChangesChoice.Cancel;

    public bool DiscardAnswer { get; set; }

    public List<string> SaveQuestions { get; } = [];

    public List<string> DiscardQuestions { get; } = [];

    public UnsavedChangesChoice AskSave(string documentName)
    {
        SaveQuestions.Add(documentName);
        return Choice;
    }

    public bool ConfirmDiscard(string documentName)
    {
        DiscardQuestions.Add(documentName);
        return DiscardAnswer;
    }
}

/// <summary>The edit collaborators of a tab under test, with delays short enough that a test never waits for them.</summary>
internal sealed class MainEditHarness
{
    public static readonly MainEditPolicy FastPolicy = new(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(5), 1_000_000, TimeSpan.FromMilliseconds(1));

    public MainEditHarness()
    {
        Services = new MainEditServices(Editors, new DelegatingDocumentWriter(() => Writer), Prompt, FastPolicy);
    }

    /// <summary>The writer saves go through; a test replaces it to watch or break a save.</summary>
    public IDocumentWriter Writer { get; set; } = new DocumentWriter();

    public FakeMarkdownEditorFactory Editors { get; } = new();

    public FakeUnsavedChangesPrompt Prompt { get; } = new();

    public MainEditServices Services { get; }
}

internal sealed class DelegatingDocumentWriter(Func<IDocumentWriter> current) : IDocumentWriter
{
    public Task<DocumentSaveResult> WriteAsync(string path, IDocumentText text, System.Text.Encoding encoding, CancellationToken cancellationToken) =>
        current().WriteAsync(path, text, encoding, cancellationToken);
}

/// <summary>Runs an action in the middle of each save, as the user typing while the file is written would.</summary>
internal sealed class HookedDocumentWriter(IDocumentWriter inner, Action duringWrite) : IDocumentWriter
{
    public async Task<DocumentSaveResult> WriteAsync(string path, IDocumentText text, System.Text.Encoding encoding, CancellationToken cancellationToken)
    {
        duringWrite();
        return await inner.WriteAsync(path, text, encoding, cancellationToken);
    }
}

internal sealed class FailingDocumentWriter(Exception failure) : IDocumentWriter
{
    public Task<DocumentSaveResult> WriteAsync(string path, IDocumentText text, System.Text.Encoding encoding, CancellationToken cancellationToken) =>
        Task.FromException<DocumentSaveResult>(failure);
}

/// <summary>Remembers what it was asked to save and can be made to fail like a save that did not happen.</summary>
internal sealed class FakeImageSaveService : IImageSaveService
{
    public List<(ImageSaveRequest Request, string Path)> Saved { get; } = [];

    public Exception? Failure { get; set; }

    public ImageSavePlan Plan(ImageSaveRequest request) => new($"{request.Name}.fake", "Fake (*.fake)|*.fake");

    public Task SaveAsync(ImageSaveRequest request, string path, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromException(Failure);
        }

        Saved.Add((request, path));
        return Task.CompletedTask;
    }
}
