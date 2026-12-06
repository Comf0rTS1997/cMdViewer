using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using cMdViewer.Core.Rendering;
using static cMdViewer.Tests.MarkdownWindowedDocumentCorpus;

namespace cMdViewer.Tests;

/// <summary>The index text is what a reader of the rendered HTML would see: no markup, decoded entities, one space between words and blocks.</summary>
public sealed partial class MarkdownWindowedTextTests
{
    private const int StreamingSeed = 20261024;
    private const int MaxPieceChars = 40;
    private const int EmSpace = 0x2003;
    private const int NoBreakSpace = 0xA0;
    private const int ZeroWidthNoBreakSpace = 0xFEFF;
    private const int LineSeparator = 0x2028;
    private const int CjkCharacter = 0x65E5;
    private const int HighSurrogate = 0xD83D;
    private const int LowSurrogate = 0xDE00;
    private const int RepeatedChars = 1000;
    private const int SingleChunk = 0;

    private static readonly MarkdownDocumentRenderer Renderer = new();

    public static TheoryData<string, string> HtmlFixtures => new()
    {
        { "<p>Hello <em>big</em> world</p>", "Hello big world" },
        { "<p>a</p><p>b</p>", "a b" },
        { "<ul>\n<li>one</li>\n<li>two</li>\n</ul>", "one two" },
        { "<p>a &amp; b &lt; c &gt; d &quot;q&quot; &copy; &#65;&#x42; &nbsp;x</p>", "a & b < c > d \"q\" " + (char)0xA9 + " AB x" },
        { "<p>&foo; &amp &#xZZ; &#; &</p>", "&foo; &amp &#xZZ; &#; &" },
        { "<p>a</p><script>var x = '<p>no</p>';</script><style>p { color: red }</style><p>b</p>", "a b" },
        { "<SCRIPT type=\"text/javascript\">if (a < b) { x('</scripted>'); }</SCRIPT>after", "after" },
        { "a<!-- hidden <b>x</b> -->b", "ab" },
        { "<a title=\"x > y\" href='<q>'>link</a>", "link" },
        { "a < b and 5<3 and <3 done", "a < b and 5<3 and <3 done" },
        { "before <b and after", "before" },
        { "<p>one</p><br><p>two<br/>three</p><hr>four", "one two three four" },
        { "<table><tr><th>a</th><th>b</th></tr><tr><td>1</td><td>2</td></tr></table>", "a b 1 2" },
        { "<p>  leading   and\ttrailing\n\nspace  </p>", "leading and trailing space" },
        { "<?php echo 1; ?>text<!DOCTYPE html>more", "textmore" },
        { "<p>unfinished <b", "unfinished" },
    };

    [Theory]
    [MemberData(nameof(HtmlFixtures))]
    public void Html_BecomesPlainText_WhateverWayItIsWritten(string html, string expected)
    {
        Assert.Equal(expected, TextOf(html));
        Assert.Equal(expected, TextOf(html, 1));
        Assert.Equal(expected, TextOf(html, 3));
    }

    [Fact]
    public void Whitespace_OfEveryKind_CollapsesToOneSpace()
    {
        var exotic = new string([(char)NoBreakSpace, (char)EmSpace, (char)ZeroWidthNoBreakSpace, (char)LineSeparator, '\v', '\f', '\r']);

        Assert.Equal("a b c", TextOf($"<p>a{exotic}b</p>\n\t<p>c</p>"));
        Assert.Equal("a b", TextOf("a&#xA0;&#8195;&thinsp;b"));
    }

    [Fact]
    public void NumericReferences_OutOfRange_BecomeTheReplacementCharacter()
    {
        Assert.Equal(((char)0xFFFD).ToString(), TextOf("&#0;"));
        Assert.Equal(((char)0xFFFD).ToString(), TextOf("&#x110000;"));
        Assert.Equal(((char)0xFFFD).ToString(), TextOf("&#xD800;"));
        Assert.Equal(char.ConvertFromUtf32(0x1F600), TextOf("&#x1F600;"));
    }

    [Theory]
    [InlineData("# Hello *World*\n\nSome `code` and **bold** text.", "Hello World Some code and bold text.")]
    [InlineData("- one\n- two\n\n1. three", "one two three")]
    [InlineData("Line one  \nline two", "Line one line two")]
    [InlineData("![alt text](pic.png) after", "after")]
    [InlineData("- [x] done\n- [ ] todo", "done todo")]
    [InlineData("| a | b |\n|---|--:|\n| 1 | 2 |", "a b 1 2")]
    [InlineData("<details><summary>Sum</summary>\n\nBody\n\n</details>", "Sum Body")]
    [InlineData("```math\nE=mc^2\n```", "\\[ E=mc^2 \\]")]
    [InlineData("```mermaid\ngraph TD; A-->B;\n```", "graph TD; A-->B;")]
    [InlineData("```csharp\nvar x = 1 < 2;\nreturn;\n```", "C#Copy var x = 1 < 2; return;")]
    [InlineData("$$\nx^2\n$$", "\\[ x^2 \\]")]
    [InlineData("<script>alert(1)</script>\n\nvisible", "visible")]
    [InlineData("---\ntitle: Front matter\n---\n\nText", "Text")]
    public void MarkdownChunk_HasTheTextOfItsRenderedHtml(string markdown, string expected)
    {
        Assert.Equal(expected, ChunkText(markdown));
    }

    [Fact]
    public void Footnote_KeepsItsReferenceNumber_AndTheBackLinkArrow()
    {
        Assert.Equal("Text1 A note." + (char)0x21A9, ChunkText("Text[^1]\n\n[^1]: A note."));
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public async Task CorpusChunks_HaveTheTextAReferenceExtractionGives(string name, int ending, int setting)
    {
        var text = WithLineEnding(Documents[name], LineEndings[ending]);
        var (target, hard) = ChunkSettings[setting];
        var renderer = new MarkdownDocumentRenderer(target, hard);
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        await ReadIndexAsync(document);

        for (var chunk = 0; chunk < document.ChunkCount; chunk++)
        {
            var html = (await document.RenderChunkAsync(chunk, CancellationToken.None)).Html;
            var expected = ReferenceText(html);

            Assert.Equal(expected, TextOf(html));
            Assert.Equal(expected, TextOf(html, MaxPieceChars));
            Assert.Equal(expected, ChunkTextOf(document, chunk));
        }
    }

    public static TheoryData<string, int, int> CorpusCases => MarkdownWindowedDocumentTests.CorpusCases;

    [Fact]
    public void ChunkText_IsStoredAsUtf8_UnlessThatIsLarger_OrCannotRoundTrip()
    {
        var ascii = new string('a', RepeatedChars);
        var accented = string.Concat(Enumerable.Repeat(new string([(char)0xE9, 't', (char)0xE9]), RepeatedChars));
        var cjk = new string((char)CjkCharacter, RepeatedChars);
        var emoji = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F600), RepeatedChars));
        var lone = "a" + (char)HighSurrogate + "b" + (char)LowSurrogate + "c";

        Assert.Equal(ascii.Length, MarkdownWindowedChunkText.Create(ascii).StoredBytes);
        Assert.Equal(accented.Length + RepeatedChars * 2, MarkdownWindowedChunkText.Create(accented).StoredBytes);
        Assert.Equal(cjk.Length * sizeof(char), MarkdownWindowedChunkText.Create(cjk).StoredBytes);
        Assert.Equal(emoji.Length * sizeof(char), MarkdownWindowedChunkText.Create(emoji).StoredBytes);
        foreach (var original in new[] { ascii, accented, cjk, emoji, lone, string.Empty })
        {
            var stored = MarkdownWindowedChunkText.Create(original);
            Assert.Equal(original, stored.Read(new char[stored.CharCount]).ToString());
        }
    }

    private static string TextOf(string html) => TextOf(html, int.MaxValue);

    // Writing in small pieces proves a tag, entity or comment cut in two still reads the same.
    private static string TextOf(string html, int pieceChars)
    {
        using var writer = new MarkdownWindowedTextWriter();
        var random = new Random(StreamingSeed);
        for (var offset = 0; offset < html.Length;)
        {
            var piece = Math.Min(pieceChars == int.MaxValue ? html.Length : random.Next(1, pieceChars + 1), html.Length - offset);
            writer.Write(html.AsSpan(offset, piece));
            offset += piece;
        }

        return writer.Text.ToString();
    }

    private static string ChunkText(string markdown)
    {
        var document = Renderer.OpenWindowed(markdown, CancellationToken.None);
        return ChunkTextOf(document, SingleChunk);
    }

    private static string ChunkTextOf(MarkdownWindowedDocument document, int chunk)
    {
        var scan = document.Scan(chunk, CancellationToken.None);
        return scan.Text.Read(new char[scan.Text.CharCount]).ToString();
    }

    // A deliberately naive extraction through regular expressions and the framework's decoder, to cross-check the streaming one.
    private static string ReferenceText(string html)
    {
        var withoutCode = RawTextPattern().Replace(html, string.Empty);
        var boundaries = BlockTagPattern().Replace(withoutCode, " ");
        var text = WebUtility.HtmlDecode(AnyTagPattern().Replace(boundaries, string.Empty));
        return WhitespacePattern().Replace(text, " ").Trim();
    }

    [GeneratedRegex("<script.*?</script>|<style.*?</style>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex RawTextPattern();

    [GeneratedRegex("</?(?:address|article|aside|blockquote|body|br|caption|dd|details|dialog|div|dl|dt|fieldset|figcaption|figure|footer|form|h[1-6]|head|header|hgroup|hr|html|li|main|nav|ol|p|pre|section|summary|table|tbody|td|tfoot|th|thead|tr|ul)(?=[\\s/>])[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTagPattern();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex AnyTagPattern();

    [GeneratedRegex("[\\s\\u00A0]+")]
    private static partial Regex WhitespacePattern();
}
