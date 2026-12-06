using cMdViewer.Editor;

namespace cMdViewer.Tests;

public sealed class MarkdownEditorSearchHighlighterTests
{
    private static List<(int Start, int Length)> Find(string text, string term)
    {
        var found = new List<(int Start, int Length)>();
        MarkdownEditorSearchHighlighter.FindMatches(text, term, found);
        return found;
    }

    [Fact]
    public void FindMatches_FindsEveryOccurrence_IgnoringCase()
    {
        Assert.Equal([(0, 4), (5, 4), (10, 4), (15, 4)], Find("Beta beta BETA beta", "beta"));
    }

    [Fact]
    public void FindMatches_DoesNotOverlapMatches()
    {
        Assert.Equal([(0, 2), (2, 2)], Find("aaaaa", "aa"));
    }

    [Fact]
    public void FindMatches_FindsAMatchAtTheVeryEnd()
    {
        Assert.Equal([(0, 3), (4, 3)], Find("end end", "end"));
    }

    [Theory]
    [InlineData("nothing here", "zebra")]
    [InlineData("short", "a much longer term")]
    [InlineData("", "term")]
    [InlineData("some text", "")]
    public void FindMatches_FindsNothing_WhenTheTermIsAbsentEmptyOrLongerThanTheText(string text, string term)
    {
        Assert.Empty(Find(text, term));
    }

    [Fact]
    public void SetTerm_ReportsWhetherAnythingChanged()
    {
        var highlighter = new MarkdownEditorSearchHighlighter();

        Assert.False(highlighter.SetTerm(string.Empty));
        Assert.True(highlighter.SetTerm("beta"));
        Assert.False(highlighter.SetTerm("beta"));
        Assert.True(highlighter.SetTerm("Beta"));
        Assert.True(highlighter.SetTerm(string.Empty));
    }
}
