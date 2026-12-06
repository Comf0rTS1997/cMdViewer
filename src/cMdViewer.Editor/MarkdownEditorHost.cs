using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace cMdViewer.Editor;

/// <summary>A Markdown text editor over AvalonEdit's rope document, which only draws the lines on screen and copies nothing it does not change.</summary>
public sealed class MarkdownEditorHost : IMarkdownEditor
{
    // Bounds what typing remembers, so a long session does not keep every keystroke alive.
    private const int UndoLimit = 4096;
    private const double EditorPaddingLeft = 8;
    private const double EditorPaddingVertical = 8;
    private const double EditorPaddingRight = 12;
    private const int WheelDeltaPerStep = 120;
    private const char Backtick = '`';
    private const char Tilde = '~';
    private const int MaxScannedTextChars = 4096;
    private const string FontFallback = ", Consolas";
    private const int ArgbAlphaShift = 24;
    private const int ArgbRedShift = 16;
    private const int ArgbGreenShift = 8;

    private readonly TextEditor editor;
    private readonly MarkdownEditorColorizer colorizer = new();
    private readonly MarkdownEditorSearchHighlighter search = new();
    private TextDocument document;
    private MarkdownEditorFenceTracker fences;
    private bool isModified;
    private bool isReplacing;
    private bool isDisposed;
    private int wheelRemainder;
    private int firstVisibleLine;
    private long revision;

    public MarkdownEditorHost()
    {
        document = CreateDocument(string.Empty);
        document.SetOwnerThread(Thread.CurrentThread);
        fences = new MarkdownEditorFenceTracker(document);
        colorizer.Attach(fences);
        editor = new TextEditor
        {
            Document = document,
            WordWrap = true,
            ShowLineNumbers = true,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(EditorPaddingLeft, EditorPaddingVertical, EditorPaddingRight, EditorPaddingVertical),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        editor.TextArea.ContextMenuOpening += OnContextMenuOpening;

        ConfigureOptions(editor.Options);
        editor.TextArea.TextView.LineTransformers.Add(colorizer);

        // After the colours, so a marked match shows its background over a code span's.
        editor.TextArea.TextView.LineTransformers.Add(search);
        editor.TextArea.TextView.ScrollOffsetChanged += OnScrollOffsetChanged;
        editor.PreviewMouseWheel += OnPreviewMouseWheel;
        editor.PreviewDragEnter += OnPreviewDragOver;
        editor.PreviewDragOver += OnPreviewDragOver;
        editor.PreviewDrop += OnPreviewDrop;
        Subscribe(document);
    }

    public event EventHandler? TextChanged;

    public event EventHandler? ModifiedChanged;

    public event EventHandler? FirstVisibleLineChanged;

    public event EventHandler<int>? ZoomStepRequested;

    public event EventHandler<IReadOnlyList<string>>? FilesDropped;

    public object View => editor;

    public bool IsModified => isModified;

    public long Revision => revision;

    public int Length => document.TextLength;

    public int LineCount => document.LineCount;

    public int FirstVisibleLine => firstVisibleLine;

    /// <summary>How many times an edit made the visible lines be coloured again because it may have moved a fence.</summary>
    internal int FenceRedraws { get; private set; }

    public bool ShowLineNumbers
    {
        get => editor.ShowLineNumbers;
        set => editor.ShowLineNumbers = value;
    }

    public async Task LoadAsync(string text, CancellationToken cancellationToken)
    {
        // The rope and its line index are built off the UI thread, which a large document would otherwise hold up.
        var built = await Task.Run(() => CreateDocument(text), cancellationToken);
        if (isDisposed)
        {
            return;
        }

        built.SetOwnerThread(Thread.CurrentThread);
        Unsubscribe(document);
        document = built;
        fences = new MarkdownEditorFenceTracker(document);
        colorizer.Attach(fences);
        editor.Document = document;
        document.UndoStack.MarkAsOriginalFile();
        Subscribe(document);
        SetModified(false);
        revision++;
    }

    public void ReplaceText(string text)
    {
        var current = document.Text;
        var prefix = current.AsSpan().CommonPrefixLength(text);
        var suffix = CommonSuffixLength(current.AsSpan(prefix), text.AsSpan(prefix));

        // The replacement passes through "modified" on its way to the text of the file, which nobody should be told about.
        isReplacing = true;
        try
        {
            // Only the stretch that differs is replaced, so the caret and the scroll position of everything around it stay.
            document.Replace(prefix, current.Length - prefix - suffix, text.Substring(prefix, text.Length - prefix - suffix));
            document.UndoStack.ClearAll();
            document.UndoStack.MarkAsOriginalFile();
        }
        finally
        {
            isReplacing = false;
        }

        SetModified(false);
    }

    public IDocumentText CreateSnapshot() => new MarkdownEditorText(document.CreateSnapshot());

    public void MarkSaved()
    {
        document.UndoStack.MarkAsOriginalFile();
        SetModified(false);
    }

    public void ApplyAppearance(EditorAppearance appearance)
    {
        var palette = MarkdownEditorPalette.Create(appearance.IsDark, ToColor(appearance.BackgroundArgb), ToColor(appearance.AccentArgb));
        editor.FontFamily = new FontFamily(appearance.FontFamily + FontFallback);
        editor.FontSize = appearance.FontSize;
        editor.Background = palette.Background;
        editor.Foreground = palette.Text;
        editor.LineNumbersForeground = palette.LineNumbers;
        editor.TextArea.SelectionBrush = palette.Selection;
        editor.TextArea.SelectionForeground = null;
        editor.TextArea.SelectionBorder = null;
        editor.TextArea.TextView.CurrentLineBackground = palette.CurrentLine;
        editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        colorizer.SetStyle(palette, editor.FontFamily);
        search.SetBrush(palette.SearchMatch);
        editor.TextArea.TextView.Redraw();
    }

    public void ScrollToLine(int line)
    {
        var number = Math.Clamp(line + 1, 1, document.LineCount);
        editor.ScrollToVerticalOffset(editor.TextArea.TextView.GetVisualTopByDocumentLine(number));
    }

    public void SetSearchTerm(string term)
    {
        if (search.SetTerm(term))
        {
            editor.TextArea.TextView.Redraw();
        }
    }

    public void Focus() => editor.TextArea.Focus();

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        Unsubscribe(document);
        editor.TextArea.TextView.ScrollOffsetChanged -= OnScrollOffsetChanged;
        editor.PreviewMouseWheel -= OnPreviewMouseWheel;
        editor.PreviewDragEnter -= OnPreviewDragOver;
        editor.PreviewDragOver -= OnPreviewDragOver;
        editor.PreviewDrop -= OnPreviewDrop;
        editor.TextArea.ContextMenuOpening -= OnContextMenuOpening;
        editor.TextArea.TextView.LineTransformers.Remove(colorizer);
        editor.TextArea.TextView.LineTransformers.Remove(search);

        // The text can be hundreds of megabytes of rope that the control tree would otherwise keep until it is collected.
        document.UndoStack.ClearAll();
        editor.Document = new TextDocument();
    }

    private static TextDocument CreateDocument(string text)
    {
        var created = new TextDocument(new StringTextSource(text));
        created.UndoStack.SizeLimit = UndoLimit;

        // The document is built on one thread and used on another; nobody touches it in between.
        created.SetOwnerThread(null);
        return created;
    }

    private static void ConfigureOptions(TextEditorOptions options)
    {
        options.EnableHyperlinks = false;
        options.EnableEmailHyperlinks = false;
        options.AllowScrollBelowDocument = true;
        options.HighlightCurrentLine = true;
        options.EnableImeSupport = true;
    }

    private static int CommonSuffixLength(ReadOnlySpan<char> first, ReadOnlySpan<char> second)
    {
        var length = 0;
        var limit = Math.Min(first.Length, second.Length);
        while (length < limit && first[^(length + 1)] == second[^(length + 1)])
        {
            length++;
        }

        return length;
    }

    private static Color ToColor(uint argb) => Color.FromArgb(
        (byte)(argb >> ArgbAlphaShift),
        (byte)(argb >> ArgbRedShift),
        (byte)(argb >> ArgbGreenShift),
        (byte)argb);

    // The menu only exists while it is open: its items ask the clipboard whether they may paste each time the UI has been idle. It is set on the way up, before the editor looks for one.
    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = CreateContextMenu();
        menu.Closed += OnContextMenuClosed;
        editor.ContextMenu = menu;
    }

    private void OnContextMenuClosed(object sender, RoutedEventArgs e)
    {
        ((ContextMenu)sender).Closed -= OnContextMenuClosed;
        editor.ContextMenu = null;
    }

    private ContextMenu CreateContextMenu()
    {
        var menu = new ContextMenu();
        foreach (var command in new RoutedUICommand?[] { ApplicationCommands.Undo, ApplicationCommands.Redo, null, ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste, null, ApplicationCommands.SelectAll })
        {
            menu.Items.Add(command is null ? new Separator() : new MenuItem { Command = command, CommandTarget = editor.TextArea });
        }

        return menu;
    }

    private void Subscribe(TextDocument target)
    {
        target.Changed += OnDocumentChanged;
        target.UndoStack.PropertyChanged += OnUndoStackChanged;
    }

    private void Unsubscribe(TextDocument target)
    {
        target.Changed -= OnDocumentChanged;
        target.UndoStack.PropertyChanged -= OnUndoStackChanged;
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        revision++;
        var line = document.GetLineByOffset(Math.Min(e.Offset, document.TextLength));
        fences.Invalidate(line.LineNumber);
        if (MayMoveFences(e, line))
        {
            // The editor only draws the lines the change touched again, and a fence moves the colours of the lines below it too.
            FenceRedraws++;
            editor.TextArea.TextView.Redraw();
        }

        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    // A fence is only ever opened or closed by a line that has a fence character in it, before the change or after it.
    private bool MayMoveFences(DocumentChangeEventArgs e, DocumentLine line)
    {
        if (HasFenceCharacter(e.RemovedText) || HasFenceCharacter(e.InsertedText) || HasFenceCharacter(line))
        {
            return true;
        }

        // A line break joins or splits lines, so the line after it may be the fence that moved.
        return (HasLineBreak(e.RemovedText) || HasLineBreak(e.InsertedText)) && line.NextLine is { } next && HasFenceCharacter(next);
    }

    private static bool HasLineBreak(ITextSource text) =>
        text.TextLength > MaxScannedTextChars || text.Text.AsSpan().IndexOfAny('\r', '\n') >= 0;

    private static bool HasFenceCharacter(ITextSource text) =>
        text.TextLength > MaxScannedTextChars || text.Text.AsSpan().IndexOfAny(Backtick, Tilde) >= 0;

    private bool HasFenceCharacter(DocumentLine line) =>
        document.GetText(line.Offset, Math.Min(line.Length, MaxScannedTextChars)).AsSpan().IndexOfAny(Backtick, Tilde) >= 0;

    private void OnUndoStackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!isReplacing && e.PropertyName == nameof(UndoStack.IsOriginalFile))
        {
            SetModified(!document.UndoStack.IsOriginalFile);
        }
    }

    private void SetModified(bool value)
    {
        if (isModified == value)
        {
            return;
        }

        isModified = value;
        ModifiedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnScrollOffsetChanged(object? sender, EventArgs e)
    {
        var textView = editor.TextArea.TextView;
        var line = (textView.GetDocumentLineByVisualTop(textView.VerticalOffset)?.LineNumber ?? 1) - 1;
        if (line == firstVisibleLine)
        {
            return;
        }

        firstVisibleLine = line;
        FirstVisibleLineChanged?.Invoke(this, EventArgs.Empty);
    }

    // The page zooms with Ctrl + wheel too; a notch is a step, and a smooth wheel adds up its small turns into whole ones.
    internal static int ZoomStepsFor(int wheelDelta, ref int remainder)
    {
        remainder += wheelDelta;
        var steps = remainder / WheelDeltaPerStep;
        remainder -= steps * WheelDeltaPerStep;
        return steps;
    }

    // The editor takes dropped text itself but would refuse a dropped file, which the app opens as a document.
    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
        {
            return;
        }

        e.Handled = true;
        FilesDropped?.Invoke(this, paths);
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            wheelRemainder = 0;
            return;
        }

        e.Handled = true;
        var steps = ZoomStepsFor(e.Delta, ref wheelRemainder);
        for (var step = 0; step < Math.Abs(steps); step++)
        {
            ZoomStepRequested?.Invoke(this, Math.Sign(steps));
        }
    }
}
