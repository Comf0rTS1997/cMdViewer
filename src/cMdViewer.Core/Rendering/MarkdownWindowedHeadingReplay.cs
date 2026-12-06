namespace cMdViewer.Core.Rendering;

/// <summary>Hands a chunk its recorded heading ids in render order, so rendering it alone gives the ids a full render assigned.</summary>
internal sealed class MarkdownWindowedHeadingReplay(int chunkIndex, string[] ids)
{
    private int next;

    public string Next(string headingText)
    {
        if (next >= ids.Length)
        {
            throw new InvalidOperationException($"Chunk {chunkIndex} has more headings than the {ids.Length} the index pass recorded; \"{headingText}\" has no id.");
        }

        return ids[next++];
    }

    /// <summary>A chunk that parses differently than it did during the pass would otherwise get ids that point at the wrong headings.</summary>
    public void EnsureAllUsed()
    {
        if (next != ids.Length)
        {
            throw new InvalidOperationException($"Chunk {chunkIndex} has {next} headings but the index pass recorded {ids.Length}.");
        }
    }
}
