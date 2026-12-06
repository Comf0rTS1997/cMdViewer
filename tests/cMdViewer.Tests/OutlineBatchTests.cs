using cMdViewer.Core.Rendering;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class OutlineBatchTests
{
    private static readonly TimeSpan JustUnderMaxAge = OutlineBatch.MaxAge - TimeSpan.FromMilliseconds(1);

    [Fact]
    public void Empty_IsNeverDue_HoweverLongItWaits()
    {
        var clock = new ManualClock();
        var batch = new OutlineBatch(clock);

        clock.Advance(OutlineBatch.MaxAge * 10);

        Assert.False(batch.IsDue);
        Assert.Empty(batch.Take());
    }

    [Fact]
    public void Take_ReturnsTheItemsInTheOrderTheyWereAdded_AndStartsAnEmptyBatch()
    {
        var batch = new OutlineBatch(new ManualClock());
        foreach (var index in Enumerable.Range(0, 5))
        {
            batch.Add(Heading(index));
        }

        var taken = batch.Take();

        Assert.Equal(Enumerable.Range(0, 5).Select(index => $"heading-{index}"), taken.Select(item => item.Id));
        Assert.Equal(0, batch.Count);
        Assert.Empty(batch.Take());
    }

    [Fact]
    public void ItemsKeepTheHeadingsTextLevelAndId()
    {
        var batch = new OutlineBatch(new ManualClock());
        batch.Add(new MarkdownHeading(3, "Nested", "nested"));

        var item = Assert.Single(batch.Take());

        Assert.Equal("nested", item.Id);
        Assert.Equal("Nested", item.Text);
        Assert.Equal(3, item.Level);
    }

    [Fact]
    public void BecomesDue_WhenItHoldsTheMaximumNumberOfItems()
    {
        var batch = new OutlineBatch(new ManualClock());

        foreach (var index in Enumerable.Range(0, OutlineBatch.MaxItems - 1))
        {
            batch.Add(Heading(index));
        }

        Assert.False(batch.IsDue);
        batch.Add(Heading(OutlineBatch.MaxItems));
        Assert.True(batch.IsDue);
    }

    [Fact]
    public void BecomesDue_OnceTheOldestItemReachesTheMaximumAge()
    {
        var clock = new ManualClock();
        var batch = new OutlineBatch(clock);
        batch.Add(Heading(0));

        clock.Advance(JustUnderMaxAge);
        batch.Add(Heading(1));
        Assert.False(batch.IsDue);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(batch.IsDue);
    }

    [Fact]
    public void AgeRestarts_WithTheFirstItemAddedAfterATake()
    {
        var clock = new ManualClock();
        var batch = new OutlineBatch(clock);
        batch.Add(Heading(0));
        clock.Advance(OutlineBatch.MaxAge);
        Assert.True(batch.IsDue);
        batch.Take();

        clock.Advance(OutlineBatch.MaxAge);
        batch.Add(Heading(1));

        Assert.False(batch.IsDue);
    }

    [Fact]
    public void TakeUpTo_HandsOverTheOldestItemsInOrder_AndKeepsTheRest()
    {
        var batch = new OutlineBatch(new ManualClock());
        foreach (var index in Enumerable.Range(0, 7))
        {
            batch.Add(Heading(index));
        }

        var first = batch.Take(3);
        var second = batch.Take(3);

        Assert.Equal(Enumerable.Range(0, 3).Select(index => $"heading-{index}"), first.Select(item => item.Id));
        Assert.Equal(Enumerable.Range(3, 3).Select(index => $"heading-{index}"), second.Select(item => item.Id));
        Assert.Equal(1, batch.Count);
        Assert.Equal("heading-6", Assert.Single(batch.Take(3)).Id);
        Assert.Empty(batch.Take(3));
    }

    [Fact]
    public void Clear_DropsWhatItHolds()
    {
        var batch = new OutlineBatch(new ManualClock());
        batch.Add(Heading(0));

        batch.Clear();

        Assert.Equal(0, batch.Count);
        Assert.False(batch.IsDue);
        Assert.Empty(batch.Take());
    }

    private static MarkdownHeading Heading(int index) => new(2, $"Heading {index}", $"heading-{index}");

    /// <summary>A clock that only moves when the test says so.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private const long TicksPerSecond = 1_000_000;

        private long now;

        public override long TimestampFrequency => TicksPerSecond;

        public override long GetTimestamp() => now;

        public void Advance(TimeSpan time) => now += (long)(time.TotalSeconds * TicksPerSecond);
    }
}
