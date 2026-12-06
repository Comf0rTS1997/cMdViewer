using System.Text;
using cMdViewer.Editor;
using ICSharpCode.AvalonEdit.Document;

namespace cMdViewer.Tests;

public sealed class MarkdownEditorFenceTrackerTests
{
    private static TextDocument Document(params string[] lines) => new(string.Join('\n', lines));

    [Fact]
    public void LinesInsideAFence_StartInIt_AndTheLineAfterItsCloseDoesNot()
    {
        var tracker = new MarkdownEditorFenceTracker(Document("text", "```", "code", "```", "text"));

        Assert.False(tracker.StateAtStart(1).IsOpen);
        Assert.False(tracker.StateAtStart(2).IsOpen);
        Assert.True(tracker.StateAtStart(3).IsOpen);
        Assert.True(tracker.StateAtStart(4).IsOpen);
        Assert.False(tracker.StateAtStart(5).IsOpen);
    }

    [Fact]
    public void AnUnclosedFence_RunsToTheEndOfTheDocument()
    {
        var tracker = new MarkdownEditorFenceTracker(Document("~~~", "a", "b", "c"));

        Assert.Equal(new MarkdownEditorFence('~', 3), tracker.StateAtStart(4));
    }

    [Fact]
    public void AskingBackwardsAndForwards_GivesTheSameAnswersAsAskingInOrder()
    {
        var lines = Enumerable.Range(0, 600).Select(index => index % 50 == 0 ? "```" : $"line {index}").ToArray();
        var tracker = new MarkdownEditorFenceTracker(Document(lines));
        var expected = Enumerable.Range(1, lines.Length).Select(line => new MarkdownEditorFenceTracker(Document(lines)).StateAtStart(line)).ToArray();

        foreach (var line in new[] { 600, 3, 450, 129, 128, 257, 1, 599, 300 })
        {
            Assert.Equal(expected[line - 1], tracker.StateAtStart(line));
        }
    }

    [Fact]
    public void AfterAnEditAboveALine_ItsStateIsWorkedOutAgain()
    {
        var document = Document("a", "b", "c", "d", "e");
        var tracker = new MarkdownEditorFenceTracker(document);
        Assert.False(tracker.StateAtStart(5).IsOpen);

        document.Insert(document.GetLineByNumber(2).Offset, "```\n");
        tracker.Invalidate(2);

        Assert.True(tracker.StateAtStart(5).IsOpen);
    }

    [Fact]
    public void AfterAnEditFarDown_EarlierLinesKeepTheirAnswers()
    {
        var lines = Enumerable.Range(0, 1000).Select(index => index == 10 ? "```" : $"line {index}").ToArray();
        var document = Document(lines);
        var tracker = new MarkdownEditorFenceTracker(document);
        Assert.True(tracker.StateAtStart(900).IsOpen);

        document.Insert(document.GetLineByNumber(500).Offset, "```\n");
        tracker.Invalidate(500);

        Assert.True(tracker.StateAtStart(400).IsOpen);
        Assert.False(tracker.StateAtStart(900).IsOpen);
    }

    [Fact]
    public void RememberedStateOfTheNextLine_IsUsedWithoutLookingAtTheDocument()
    {
        var tracker = new MarkdownEditorFenceTracker(Document("a", "b"));
        var fence = new MarkdownEditorFence('`', 4);

        tracker.Remember(1, fence);

        Assert.Equal(fence, tracker.StateAtStart(2));
    }

    [Fact]
    public void AHugeDocument_IsAnsweredWithoutScanningItAll()
    {
        var builder = new StringBuilder();
        for (var line = 0; line < 400_000; line++)
        {
            builder.Append(line == 399_000 ? "```" : "some text of the line").Append('\n');
        }

        var tracker = new MarkdownEditorFenceTracker(new TextDocument(builder.ToString()));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        // Once the checkpoints exist, a line near the end costs at most one stretch of lines.
        tracker.StateAtStart(399_900);
        tracker.Invalidate(399_500);
        var state = tracker.StateAtStart(399_900);

        Assert.True(state.IsOpen);
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10));
    }
}
