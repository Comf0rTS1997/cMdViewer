using cMdViewer.Core.Rendering;

namespace cMdViewer.ViewModels;

/// <summary>Holds the outline items of the sections shown so far until there are enough, or they are old enough, to go into the bound list together.</summary>
public sealed class OutlineBatch
{
    // Each addition makes the list view relayout, so a load adds items a few times a second rather than once per section.
    public const int MaxItems = 512;

    public static readonly TimeSpan MaxAge = TimeSpan.FromMilliseconds(100);

    private readonly TimeProvider time;
    private readonly Queue<OutlineItem> items = new();
    private long firstAddedAt;

    public OutlineBatch()
        : this(TimeProvider.System)
    {
    }

    public OutlineBatch(TimeProvider time)
    {
        this.time = time;
    }

    public int Count => items.Count;

    public bool IsDue => items.Count >= MaxItems || (items.Count > 0 && time.GetElapsedTime(firstAddedAt) >= MaxAge);

    public void Add(MarkdownHeading heading)
    {
        if (items.Count == 0)
        {
            firstAddedAt = time.GetTimestamp();
        }

        items.Enqueue(new OutlineItem(heading));
    }

    /// <summary>Hands over everything held, in the order it was added, and starts an empty batch.</summary>
    public OutlineItem[] Take()
    {
        var taken = items.ToArray();
        items.Clear();
        return taken;
    }

    /// <summary>Hands over the oldest items, at most the given number, so a very long outline can reach the list a slice at a time.</summary>
    public OutlineItem[] Take(int maxItems)
    {
        var taken = new OutlineItem[Math.Min(maxItems, items.Count)];
        for (var index = 0; index < taken.Length; index++)
        {
            taken[index] = items.Dequeue();
        }

        // The age of what is left restarts, since the oldest items have just gone.
        firstAddedAt = time.GetTimestamp();
        return taken;
    }

    public void Clear() => items.Clear();
}
