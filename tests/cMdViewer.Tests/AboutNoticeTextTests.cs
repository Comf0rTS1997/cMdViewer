using cMdViewer.Services;

namespace cMdViewer.Tests;

public sealed class AboutNoticeTextTests
{
    [Fact]
    public void Reflow_JoinsWrappedLines_AndKeepsBlankLinesAsParagraphBreaks()
    {
        var result = AboutNoticeText.Reflow("The above copyright notice and this permission\nnotice shall be included.\n\nTHE SOFTWARE IS PROVIDED\n\"AS IS\".");

        Assert.Equal("The above copyright notice and this permission notice shall be included.\n\nTHE SOFTWARE IS PROVIDED \"AS IS\".", result);
    }

    [Fact]
    public void Reflow_KeepsEveryListItemInAParagraphOfItsOwn()
    {
        var result = AboutNoticeText.Reflow("Redistributions:\n* First item runs\n  over two lines.\n* Second item.\n1. DEFINITIONS\na) in the case of the initial\n   Contributor, and\nb) next");

        Assert.Equal("Redistributions:\n\n* First item runs over two lines.\n\n* Second item.\n\n1. DEFINITIONS\n\na) in the case of the initial Contributor, and\n\nb) next", result);
    }

    [Fact]
    public void Reflow_StartsEveryCopyrightLineInAParagraphOfItsOwn()
    {
        var result = AboutNoticeText.Reflow("Copyright (c) 1998 First Author\nCopyright (c) 2001 Second Author\n\nPermission is granted.");

        Assert.Equal("Copyright (c) 1998 First Author\n\nCopyright (c) 2001 Second Author\n\nPermission is granted.", result);
    }

    [Fact]
    public void Reflow_AttachesALineThatStartsWithPunctuationWithoutASpace()
    {
        var result = AboutNoticeText.Reflow("with or without modification\n, are permitted");

        Assert.Equal("with or without modification, are permitted", result);
    }

    [Fact]
    public void Reflow_DropsRuleLines_AndEndsTheParagraphAtEachOne()
    {
        var result = AboutNoticeText.Reflow("Heading\n=========\nBody text\n----\nMore");

        Assert.Equal("Heading\n\nBody text\n\nMore", result);
    }

    [Fact]
    public void Reflow_TreatsWindowsLineEndingsLikeUnixOnes()
    {
        Assert.Equal("first line\n\nsecond", AboutNoticeText.Reflow("first\r\nline\r\n\r\nsecond"));
    }

    [Fact]
    public void Reflow_CollapsesTabsAndRepeatedSpaces()
    {
        Assert.Equal("1. Name with gaps", AboutNoticeText.Reflow("1.\tName   with  gaps"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n \r\n\t")]
    public void Reflow_OfNothing_IsEmpty(string text)
    {
        Assert.Equal(string.Empty, AboutNoticeText.Reflow(text));
    }
}
