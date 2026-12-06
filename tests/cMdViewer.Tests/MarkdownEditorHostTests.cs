using System.Text;
using System.Windows.Media;
using cMdViewer.Core.Editing;
using cMdViewer.Editor;
using ICSharpCode.AvalonEdit;

namespace cMdViewer.Tests;

[Collection(WpfCollection.Name)]
public sealed class MarkdownEditorHostTests
{
    private const uint DarkBackground = 0xFF202020;
    private const uint Accent = 0xFF0078D4;

    private readonly WpfAppFixture wpf;

    public MarkdownEditorHostTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    private Task<T> OnUiAsync<T>(Func<Task<T>> action) => wpf.Dispatcher.InvokeAsync(action).Task.Unwrap();

    private Task OnUiAsync(Func<Task> action) => wpf.RunAsync(action);

    private static TextEditor Control(MarkdownEditorHost host) => (TextEditor)host.View;

    private async Task<T> WithEditorAsync<T>(string text, Func<MarkdownEditorHost, Task<T>> test) =>
        await OnUiAsync(async () =>
        {
            using var host = new MarkdownEditorHost();
            await host.LoadAsync(text, CancellationToken.None);
            return await test(host);
        });

    /// <summary>The stretches of the document's lines that carry a background, as line, start and length; the lines are built without a layout pass, which an editor that is not shown cannot do.</summary>
    private static List<(int Line, int Start, int Length)> MarkedStretches(TextEditor control)
    {
        var view = control.TextArea.TextView;
        var marked = new List<(int Line, int Start, int Length)>();
        foreach (var documentLine in control.Document.Lines)
        {
            marked.AddRange(view.GetOrConstructVisualLine(documentLine).Elements
                .Where(element => element.TextRunProperties.BackgroundBrush is not null)
                .Select(element => (documentLine.LineNumber - 1, element.RelativeTextOffset, element.DocumentLength)));
        }

        return marked;
    }

    [Fact]
    public async Task SetSearchTerm_MarksEveryOccurrenceOnScreen_IgnoringCase_AndAnEmptyTermClearsThem()
    {
        var (marked, cleared) = await WithEditorAsync("Alpha beta\nBETA gamma beta", host =>
        {
            host.ApplyAppearance(new EditorAppearance(false, "Consolas", 14, 0xFFFFFFFF, Accent));
            host.SetSearchTerm("beta");
            var found = MarkedStretches(Control(host));
            host.SetSearchTerm(string.Empty);
            return Task.FromResult((found, MarkedStretches(Control(host))));
        });

        Assert.Equal([(0, 6, 4), (1, 0, 4), (1, 11, 4)], marked);
        Assert.Empty(cleared);
    }

    [Fact]
    public async Task SetSearchTerm_FollowsEditsOfTheTextAfterwards()
    {
        var marked = await WithEditorAsync("one\ntwo", host =>
        {
            host.ApplyAppearance(new EditorAppearance(true, "Consolas", 14, DarkBackground, Accent));
            host.SetSearchTerm("two");
            Control(host).Document.Insert(0, "two ");
            return Task.FromResult(MarkedStretches(Control(host)));
        });

        Assert.Equal([(0, 0, 3), (1, 0, 3)], marked);
    }

    [Fact]
    public async Task LoadAsync_ShowsTheText_AsTheUnmodifiedDocument()
    {
        var (text, modified, lines) = await WithEditorAsync("one\ntwo\nthree", host =>
            Task.FromResult((Control(host).Text, host.IsModified, host.LineCount)));

        Assert.Equal("one\ntwo\nthree", text);
        Assert.False(modified);
        Assert.Equal(3, lines);
    }

    [Fact]
    public async Task TypingModifiesTheDocument_AndUndoingEverythingMakesItCleanAgain()
    {
        var states = await WithEditorAsync("abc", host =>
        {
            var changes = new List<bool>();
            host.ModifiedChanged += (_, _) => changes.Add(host.IsModified);
            var document = Control(host).Document;

            document.Insert(3, "d");
            document.Insert(4, "e");
            document.UndoStack.Undo();
            document.UndoStack.Undo();
            return Task.FromResult(changes);
        });

        Assert.Equal([true, false], states);
    }

    [Fact]
    public async Task EveryChange_RaisesTextChangedAndCountsARevision()
    {
        var (changes, revisions) = await WithEditorAsync("abc", host =>
        {
            var raised = 0;
            host.TextChanged += (_, _) => raised++;
            var before = host.Revision;
            var document = Control(host).Document;

            document.Insert(0, "x");
            document.Remove(0, 1);
            return Task.FromResult((raised, host.Revision - before));
        });

        Assert.Equal(2, changes);
        Assert.Equal(2, revisions);
    }

    [Fact]
    public async Task ASnapshot_IsNotChangedByLaterEdits_AndCanBeReadOnAnotherThread()
    {
        var (frozen, written) = await WithEditorAsync("before", async host =>
        {
            var snapshot = host.CreateSnapshot();
            Control(host).Document.Insert(0, "NEW ");

            var onWorker = await Task.Run(snapshot.GetText);
            var writer = new StringWriter();
            snapshot.WriteTo(writer);
            return (onWorker, writer.ToString());
        });

        Assert.Equal("before", frozen);
        Assert.Equal("before", written);
    }

    [Fact]
    public async Task MarkSaved_MakesTheCurrentTextTheUnmodifiedOne()
    {
        var modified = await WithEditorAsync("abc", host =>
        {
            Control(host).Document.Insert(0, "x");
            host.MarkSaved();
            return Task.FromResult(host.IsModified);
        });

        Assert.False(modified);
    }

    [Fact]
    public async Task ReplaceText_SetsTheNewTextAsUnmodified_AndForgetsTheUndoHistory()
    {
        var (text, modified, canUndo) = await WithEditorAsync("keep this\nold line\nkeep that", host =>
        {
            Control(host).Document.Insert(0, "typed ");
            host.ReplaceText("keep this\nNEW line\nkeep that");
            return Task.FromResult((Control(host).Text, host.IsModified, Control(host).Document.UndoStack.CanUndo));
        });

        Assert.Equal("keep this\nNEW line\nkeep that", text);
        Assert.False(modified);
        Assert.False(canUndo);
    }

    [Fact]
    public async Task ReplaceText_OnlyTouchesWhatDiffers_SoTheCaretBelowItMoves()
    {
        var caret = await WithEditorAsync("aaa\nbbb\nccc", host =>
        {
            Control(host).CaretOffset = Control(host).Text.Length;
            host.ReplaceText("aaa\nBBBBBB\nccc");
            return Task.FromResult(Control(host).CaretOffset);
        });

        Assert.Equal("aaa\nBBBBBB\nccc".Length, caret);
    }

    [Fact]
    public async Task ReplaceText_WithTheSameText_ChangesNothing()
    {
        var (revisionMoved, text) = await WithEditorAsync("same", host =>
        {
            var before = host.Revision;
            host.ReplaceText("same");
            return Task.FromResult((host.Revision != before, Control(host).Text));
        });

        Assert.Equal("same", text);
        Assert.False(revisionMoved);
    }

    [Fact]
    public async Task ShowLineNumbers_ReachesTheControl()
    {
        var (on, off) = await WithEditorAsync("a", host =>
        {
            host.ShowLineNumbers = true;
            var shown = Control(host).ShowLineNumbers;
            host.ShowLineNumbers = false;
            return Task.FromResult((shown, Control(host).ShowLineNumbers));
        });

        Assert.True(on);
        Assert.False(off);
    }

    [Fact]
    public async Task ApplyAppearance_SetsFontSizeAndColorsFromTheTheme()
    {
        var (size, family, background) = await WithEditorAsync("a", host =>
        {
            host.ApplyAppearance(new EditorAppearance(true, "Consolas", 13.5, DarkBackground, Accent));
            return Task.FromResult((Control(host).FontSize, Control(host).FontFamily.Source, (Control(host).Background as SolidColorBrush)?.Color));
        });

        Assert.Equal(13.5, size);
        Assert.StartsWith("Consolas", family);
        Assert.Equal(Color.FromRgb(0x20, 0x20, 0x20), background);
    }

    [Theory]
    [InlineData(120, 1)]
    [InlineData(-120, -1)]
    [InlineData(360, 3)]
    [InlineData(30, 0)]
    public void ZoomStepsFor_CountsWholeNotches(int delta, int expected)
    {
        var remainder = 0;

        Assert.Equal(expected, MarkdownEditorHost.ZoomStepsFor(delta, ref remainder));
    }

    [Fact]
    public void ZoomStepsFor_AddsUpTheSmallTurnsOfASmoothWheel()
    {
        var remainder = 0;

        var steps = Enumerable.Range(0, 8).Select(_ => MarkdownEditorHost.ZoomStepsFor(30, ref remainder)).ToArray();

        Assert.Equal([0, 0, 0, 1, 0, 0, 0, 1], steps);
    }

    [Fact]
    public async Task TypingProse_NeverAsksForTheFenceColoursOfTheLinesBelowToBeDrawnAgain()
    {
        var redraws = await WithEditorAsync("some text\n```\ncode\n```\nmore\n", host =>
        {
            var document = Control(host).Document;
            document.Insert(4, "x");
            document.Insert(5, " words");
            document.Remove(4, 2);
            return Task.FromResult(host.FenceRedraws);
        });

        Assert.Equal(0, redraws);
    }

    [Fact]
    public async Task TypingOrDeletingAFenceCharacter_AsksForTheLinesBelowToBeDrawnAgain()
    {
        var redraws = await WithEditorAsync("some text\n```\ncode\n```\nmore\n", host =>
        {
            var document = Control(host).Document;
            document.Insert(0, "`");
            var typed = host.FenceRedraws;
            document.Remove(document.GetLineByNumber(2).Offset, 1);
            return Task.FromResult((typed, host.FenceRedraws));
        });

        Assert.Equal((1, 2), redraws);
    }

    [Fact]
    public async Task SplittingOrJoiningAFenceLine_AsksForTheLinesBelowToBeDrawnAgain()
    {
        var redraws = await WithEditorAsync("text\n```js\ncode\n```\n", host =>
        {
            var document = Control(host).Document;
            var fence = document.GetLineByNumber(2);
            document.Insert(fence.Offset + 3, "\n");
            var split = host.FenceRedraws;
            document.Remove(fence.Offset + 3, 1);
            return Task.FromResult((split, host.FenceRedraws));
        });

        Assert.Equal((1, 2), redraws);
    }

    [Fact]
    public async Task DeletingAWholeLineThatHoldsAFence_AsksForTheLinesBelowToBeDrawnAgain()
    {
        var redraws = await WithEditorAsync("text\n```\ncode\n```\nmore\n", host =>
        {
            var document = Control(host).Document;
            var fence = document.GetLineByNumber(2);
            document.Remove(fence.Offset, fence.TotalLength);
            return Task.FromResult(host.FenceRedraws);
        });

        Assert.Equal(1, redraws);
    }

    [Fact]
    public async Task TheContextMenu_IsNotBuiltUntilItIsAskedFor()
    {
        var menu = await WithEditorAsync("text", host => Task.FromResult(Control(host).ContextMenu));

        Assert.Null(menu);
    }

    [Fact]
    public async Task ReplacingTheText_OfAnUnmodifiedDocument_NeverTellsAnyoneItWasModified()
    {
        var changes = await WithEditorAsync("one\ntwo\n", host =>
        {
            var raised = new List<bool>();
            host.ModifiedChanged += (_, _) => raised.Add(host.IsModified);

            host.ReplaceText("one\nTWO\n");
            return Task.FromResult(raised);
        });

        Assert.Empty(changes);
    }

    [Fact]
    public async Task ADocumentOfAMillionLines_LoadsOffTheUiThread_AndNothingIsDrawnForIt()
    {
        var text = string.Join('\n', Enumerable.Range(0, 1_000_000).Select(line => $"line {line} of the document"));

        var lines = await WithEditorAsync(text, host => Task.FromResult(host.LineCount));

        Assert.Equal(1_000_000, lines);
    }

    [Fact]
    public async Task Dispose_ReleasesTheText_AndAllowsAnotherDispose()
    {
        var length = await OnUiAsync(async () =>
        {
            var host = new MarkdownEditorHost();
            await host.LoadAsync(new string('x', 100_000), CancellationToken.None);
            host.Dispose();
            host.Dispose();
            return Control(host).Document.TextLength;
        });

        Assert.Equal(0, length);
        Assert.Empty(wpf.TakeUnhandledExceptions());
    }

    [Fact]
    public async Task LoadAsync_AfterDispose_DoesNotThrow()
    {
        await OnUiAsync(async () =>
        {
            var host = new MarkdownEditorHost();
            var loading = host.LoadAsync("text", CancellationToken.None);
            host.Dispose();
            await loading;
        });

        Assert.Empty(wpf.TakeUnhandledExceptions());
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10_000)]
    public async Task ScrollToLine_AcceptsAnyLine_EvenBeforeTheControlHasBeenLaidOut(int line)
    {
        var lines = await WithEditorAsync("one\ntwo\nthree", host =>
        {
            host.ScrollToLine(line);
            return Task.FromResult(host.LineCount);
        });

        Assert.Equal(3, lines);
    }
}
