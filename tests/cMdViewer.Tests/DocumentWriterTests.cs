using System.Text;
using cMdViewer.Core.Documents;

namespace cMdViewer.Tests;

public sealed class DocumentWriterTests : IDisposable
{
    private const string Sample = "# Héllo\r\n\r\nWörld ☃\r\n";

    private readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "cmdviewer-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly DocumentReader reader;
    private readonly DocumentWriter writer = new();

    public DocumentWriterTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        reader = new DocumentReader(Encoding.GetEncoding(1252), 1024 * 1024);
    }

    public void Dispose() => Directory.Delete(directory, true);

    private string Create(byte[] bytes)
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".md");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task Write_Utf8_HasNoByteOrderMark()
    {
        var path = Create([]);

        var result = await writer.WriteAsync(path, new StringDocumentText(Sample), DocumentEncodings.Utf8, CancellationToken.None);

        Assert.Equal(Encoding.UTF8.GetBytes(Sample), File.ReadAllBytes(path));
        Assert.Equal("UTF-8", result.EncodingName);
        Assert.Equal(new FileInfo(path).Length, result.SizeInBytes);
    }

    [Fact]
    public async Task Write_KeepsLineEndingsExactlyAsGiven()
    {
        var path = Create([]);

        await writer.WriteAsync(path, new StringDocumentText("a\nb\r\nc\rd"), DocumentEncodings.Utf8, CancellationToken.None);

        Assert.Equal("a\nb\r\nc\rd", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    [InlineData("utf32le")]
    [InlineData("utf8")]
    public async Task ReadThenWrite_WithTheEncodingTheReaderGave_ReproducesTheFileByteForByte(string kind)
    {
        Encoding encoding = kind switch
        {
            "utf8bom" => new UTF8Encoding(true),
            "utf16le" => new UnicodeEncoding(false, true),
            "utf16be" => new UnicodeEncoding(true, true),
            "utf32le" => new UTF32Encoding(false, true),
            _ => new UTF8Encoding(false),
        };
        byte[] original = [.. encoding.GetPreamble(), .. encoding.GetBytes(Sample)];
        var path = Create(original);
        var source = await reader.ReadAsync(path, CancellationToken.None);

        var result = await writer.WriteAsync(path, new StringDocumentText(source.Text), source.Encoding, CancellationToken.None);

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(source.EncodingName, result.EncodingName);
    }

    [Fact]
    public async Task LegacyCodePageFile_StaysInItsCodePage()
    {
        var path = Create([0x63, 0x61, 0x66, 0xE9]);
        var source = await reader.ReadAsync(path, CancellationToken.None);

        await writer.WriteAsync(path, new StringDocumentText("café au lait é"), source.Encoding, CancellationToken.None);

        Assert.Equal([.. "caf"u8, 0xE9, .. " au lait "u8, 0xE9], File.ReadAllBytes(path));
    }

    [Fact]
    public async Task LegacyCodePageFile_GivenTextItCannotHold_IsSavedAsUtf8InsteadOfLosingCharacters()
    {
        var path = Create([0x63, 0x61, 0x66, 0xE9]);
        var source = await reader.ReadAsync(path, CancellationToken.None);

        var result = await writer.WriteAsync(path, new StringDocumentText("café ☃"), source.Encoding, CancellationToken.None);

        Assert.Equal("UTF-8", result.EncodingName);
        Assert.Equal("café ☃", File.ReadAllText(path, new UTF8Encoding(false, true)));
        Assert.NotEqual(source.EncodingName, result.EncodingName);
    }

    [Fact]
    public async Task Write_OfTextThatNoEncodingCanHold_FailsLikeAnyOtherSaveThatDidNotHappen()
    {
        var path = Create("old"u8.ToArray());

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            writer.WriteAsync(path, new StringDocumentText("half a pair: \ud83d"), DocumentEncodings.Utf8, CancellationToken.None));

        Assert.IsType<EncoderFallbackException>(failure.InnerException);
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task Write_ToASymbolicLink_WritesTheFileItPointsTo_AndKeepsTheLink()
    {
        var target = Create("old"u8.ToArray());
        var link = Path.Combine(directory, "link.md");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // Making a link needs a privilege this machine did not give the test; there is nothing to check without one.
            return;
        }

        await writer.WriteAsync(link, new StringDocumentText("new"), DocumentEncodings.Utf8, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    [Fact]
    public async Task Write_ReplacesTheFileAndLeavesNoTemporaryFileBehind()
    {
        var path = Create("old"u8.ToArray());

        await writer.WriteAsync(path, new StringDocumentText("new"), DocumentEncodings.Utf8, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task Write_ToAFileDeletedMeanwhile_CreatesItAgain()
    {
        var path = Create("old"u8.ToArray());
        File.Delete(path);

        await writer.WriteAsync(path, new StringDocumentText("new"), DocumentEncodings.Utf8, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public async Task Write_Cancelled_LeavesTheFileAsItWasAndNoTemporaryFile()
    {
        var path = Create("old"u8.ToArray());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.WriteAsync(path, new StringDocumentText("new"), DocumentEncodings.Utf8, cancellation.Token));

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task Write_ToAReadOnlyFile_FailsAndKeepsTheFile()
    {
        var path = Create("old"u8.ToArray());
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                writer.WriteAsync(path, new StringDocumentText("new"), DocumentEncodings.Utf8, CancellationToken.None));

            Assert.Equal("old", File.ReadAllText(path));
            Assert.Equal([path], Directory.GetFileSystemEntries(directory));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }
}
