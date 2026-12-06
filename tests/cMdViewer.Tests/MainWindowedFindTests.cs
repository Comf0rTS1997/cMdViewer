using System.Globalization;
using cMdViewer.Core.Rendering;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

/// <summary>The active match, wraparound, reconciliation with the page's counts and the status text of a find over a windowed document.</summary>
public sealed class MainWindowedFindTests
{
    private const string Term = "term";

    // Matches per chunk: the first chunk has two, the second none, the third three, the fourth one.
    private static readonly int[] Counts = [2, 0, 3, 1];

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 0)]
    public void Start_SelectsTheFirstMatchOfTheReadersChunkOrAfterIt_AndWrapsPastTheLastOne(int startChunk, int expectedChunk)
    {
        var find = MainWindowedFind.Start(Result(Counts), startChunk);

        Assert.Equal((expectedChunk, 0), find.Active);
    }

    [Fact]
    public void Start_AfterTheLastMatch_WrapsToTheFirstMatchOfTheDocument()
    {
        var find = MainWindowedFind.Start(Result([2, 1, 0, 0]), 3);

        Assert.Equal((0, 0), find.Active);
    }

    [Fact]
    public void Start_WithoutMatches_HasNoActiveMatchAndSaysSo()
    {
        var find = MainWindowedFind.Start(Result([0, 0]), 1);

        Assert.Null(find.Active);
        Assert.Equal("No results", find.FormatStatus());
        find.Step(1);
        Assert.Null(find.Active);
    }

    [Fact]
    public void Step_WalksEveryMatchInOrder_AndWrapsInBothDirections()
    {
        var find = MainWindowedFind.Start(Result(Counts), 0);
        var forward = new List<(int Chunk, int Ordinal)> { find.Active!.Value };

        for (var step = 0; step < 6; step++)
        {
            find.Step(1);
            forward.Add(find.Active!.Value);
        }

        Assert.Equal(new[] { (0, 0), (0, 1), (2, 0), (2, 1), (2, 2), (3, 0), (0, 0) }, forward);

        find.Step(-1);

        Assert.Equal((3, 0), find.Active);
    }

    [Fact]
    public void Step_WithNoActiveMatch_StartsAtTheFirstForwardAndTheLastBackward()
    {
        var forward = MainWindowedFind.Start(Result([0, 0]), 0);
        Assert.True(forward.Reconcile(1, 2));
        var backward = MainWindowedFind.Start(Result([0, 0]), 0);
        Assert.True(backward.Reconcile(1, 2));

        forward.Step(1);
        backward.Step(-1);

        Assert.Equal((1, 0), forward.Active);
        Assert.Equal((1, 1), backward.Active);
        Assert.Equal("1 of 2", forward.FormatStatus());
        Assert.Equal("2 of 2", backward.FormatStatus());
    }

    [Fact]
    public void Reconcile_WithTheSameCount_ChangesNothing()
    {
        var find = MainWindowedFind.Start(Result(Counts), 0);

        Assert.False(find.Reconcile(2, 3));
        Assert.False(find.Reconcile(99, 3));
        Assert.False(find.Reconcile(-1, 3));
        Assert.Equal(6, find.Total);
    }

    [Fact]
    public void Reconcile_OfAnEarlierChunk_ChangesTheNumbering_NotTheMatchTheReaderIsAt()
    {
        var find = MainWindowedFind.Start(Result(Counts), 0);
        find.Step(1);
        find.Step(1);
        Assert.Equal("3 of 6", find.FormatStatus());

        Assert.True(find.Reconcile(0, 5));

        Assert.Equal((2, 0), find.Active);
        Assert.Equal("6 of 9", find.FormatStatus());
    }

    [Fact]
    public void Reconcile_OfTheActiveChunk_ClampsTheOrdinal_ThenMovesOnWhenTheChunkHasNoMatchLeft()
    {
        var find = MainWindowedFind.Start(Result(Counts), 2);
        find.Step(1);
        find.Step(1);
        Assert.Equal((2, 2), find.Active);

        Assert.True(find.Reconcile(2, 2));
        Assert.Equal((2, 1), find.Active);

        Assert.True(find.Reconcile(2, 0));
        Assert.Equal((3, 0), find.Active);
        Assert.Equal("3 of 3", find.FormatStatus());
    }

    [Fact]
    public void Reconcile_ToNoMatchesAtAll_DropsTheActiveMatch()
    {
        var find = MainWindowedFind.Start(Result([1, 0]), 0);

        Assert.True(find.Reconcile(0, 0));

        Assert.Null(find.Active);
        Assert.Equal("No results", find.FormatStatus());
    }

    [Fact]
    public void Reconcile_ToMatchesWhereTheIndexFoundNone_ShowsTheCountWithoutAnActiveMatch()
    {
        var find = MainWindowedFind.Start(Result([0, 0]), 0);

        Assert.True(find.Reconcile(1, 4));

        Assert.Null(find.Active);
        Assert.Equal("4 results", find.FormatStatus());
    }

    [Fact]
    public void Status_GroupsThousandsLikeTheCurrentCulture()
    {
        var find = MainWindowedFind.Start(Result([12_345, 0]), 0);
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.Equal("1 of 12,345", find.FormatStatus());

            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("1 of 12.345", find.FormatStatus());
            Assert.Equal("Indexing… 43%", MainWindowedFind.FormatIndexing(43));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static MarkdownWindowedSearchResult Result(int[] counts) => new(Term, counts);
}
