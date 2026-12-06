using ICSharpCode.AvalonEdit.Document;

namespace cMdViewer.Editor;

/// <summary>Knows which fenced code block each line of a document starts in, remembering one state per stretch of lines so an edit costs one stretch, not the document above it.</summary>
internal sealed class MarkdownEditorFenceTracker
{
    private const int CheckpointStride = 128;

    private readonly TextDocument document;

    // Entry k is the state at the start of line k * stride + 1.
    private readonly List<MarkdownEditorFence> checkpoints = [MarkdownEditorFence.None];
    private int cachedLine;
    private MarkdownEditorFence cachedState;

    public MarkdownEditorFenceTracker(TextDocument document)
    {
        this.document = document;
    }

    /// <summary>The fence the one-based line starts in.</summary>
    public MarkdownEditorFence StateAtStart(int lineNumber)
    {
        if (lineNumber == cachedLine)
        {
            return cachedState;
        }

        // The colorizer asks for the lines of a screen in order, so the line after the last answer is nearly always the next one.
        var (line, state) = lineNumber > cachedLine && cachedLine > 0 && lineNumber - cachedLine <= CheckpointStride
            ? (cachedLine, cachedState)
            : NearestCheckpoint(lineNumber);
        return Advance(line, state, lineNumber);
    }

    /// <summary>Forgets what was computed below the line, which an edit on it may have changed.</summary>
    public void Invalidate(int lineNumber)
    {
        var keep = ((lineNumber - 1) / CheckpointStride) + 1;
        if (keep < checkpoints.Count)
        {
            checkpoints.RemoveRange(keep, checkpoints.Count - keep);
        }

        if (cachedLine > lineNumber)
        {
            cachedLine = 0;
        }
    }

    /// <summary>Notes the state after a line the colorizer has just scanned, so the next line needs no search.</summary>
    public void Remember(int lineNumber, MarkdownEditorFence stateAfter)
    {
        cachedLine = lineNumber + 1;
        cachedState = stateAfter;
    }

    private (int Line, MarkdownEditorFence State) NearestCheckpoint(int lineNumber)
    {
        var index = Math.Min((lineNumber - 1) / CheckpointStride, checkpoints.Count - 1);
        return ((index * CheckpointStride) + 1, checkpoints[index]);
    }

    private MarkdownEditorFence Advance(int fromLine, MarkdownEditorFence state, int toLine)
    {
        for (var line = fromLine; line < toLine; line++)
        {
            var segment = document.GetLineByNumber(line);
            var length = Math.Min(segment.Length, MarkdownEditorLineScanner.MaxScannedChars);
            state = MarkdownEditorLineScanner.Advance(document.GetText(segment.Offset, length), state);
            RecordCheckpoint(line + 1, state);
        }

        cachedLine = toLine;
        cachedState = state;
        return state;
    }

    private void RecordCheckpoint(int lineNumber, MarkdownEditorFence state)
    {
        if ((lineNumber - 1) % CheckpointStride == 0 && (lineNumber - 1) / CheckpointStride == checkpoints.Count)
        {
            checkpoints.Add(state);
        }
    }
}
