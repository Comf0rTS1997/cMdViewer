using System.Text;
using cMdViewer.Core.Documents;

namespace cMdViewer.Tests;

public sealed class DocumentReaderTests : IDisposable
{
    private const int LengthBeforeGrowing = 3;
    private const int BytesCutOff = 10;
    private const int SmallLimit = 4;

    private readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "cmdviewer-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly DocumentReader reader;

    public DocumentReaderTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        reader = new DocumentReader(Encoding.GetEncoding(1252), 1024 * 1024);
    }

    public void Dispose() => Directory.Delete(directory, true);

    private string Write(byte[] bytes)
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".md");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task Utf8Bom_IsStripped()
    {
        var path = Write([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("héllo")]);
        var source = await reader.ReadAsync(path, CancellationToken.None);

        Assert.Equal("héllo", source.Text);
        Assert.Equal("UTF-8 with BOM", source.EncodingName);
    }

    [Fact]
    public async Task EachFile_ComesWithTheEncodingToSaveItBackIn()
    {
        var plain = await reader.ReadAsync(Write("hé"u8.ToArray()), CancellationToken.None);
        var marked = await reader.ReadAsync(Write([.. Encoding.UTF8.GetPreamble(), .. "hé"u8]), CancellationToken.None);
        var legacy = await reader.ReadAsync(Write([0x63, 0x61, 0x66, 0xE9]), CancellationToken.None);

        Assert.Empty(plain.Encoding.GetPreamble());
        Assert.Equal(65001, plain.Encoding.CodePage);
        Assert.Equal(Encoding.UTF8.GetPreamble(), marked.Encoding.GetPreamble());
        Assert.Equal(1252, legacy.Encoding.CodePage);
        Assert.Equal("windows-1252", legacy.EncodingName);
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x63, 0x61, 0x66, 0xE9 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0xD8, 0x41, 0x00 })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0xD8, 0x00, 0x00, 0x41 })]
    public async Task AMarkedFile_WithBytesThatDoNotDecode_CannotBeSavedBack(byte[] bytes)
    {
        var source = await reader.ReadAsync(Write(bytes), CancellationToken.None);

        Assert.False(source.CanSaveBack);
    }

    [Fact]
    public async Task EveryOtherFile_CanBeSavedBack()
    {
        var plain = await reader.ReadAsync(Write("héllo"u8.ToArray()), CancellationToken.None);
        var marked = await reader.ReadAsync(Write([.. Encoding.UTF8.GetPreamble(), .. "héllo"u8]), CancellationToken.None);
        var wide = await reader.ReadAsync(Write([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("héllo")]), CancellationToken.None);
        var legacy = await reader.ReadAsync(Write([0x63, 0x61, 0x66, 0xE9]), CancellationToken.None);

        Assert.All(new[] { plain, marked, wide, legacy }, source => Assert.True(source.CanSaveBack));
    }

    [Fact]
    public async Task TheEncodingOfALegacyFile_RefusesACharacterItCannotHold()
    {
        var legacy = await reader.ReadAsync(Write([0x63, 0x61, 0x66, 0xE9]), CancellationToken.None);

        Assert.Throws<EncoderFallbackException>(() => legacy.Encoding.GetBytes("snowman ☃"));
    }

    [Fact]
    public async Task Utf16Le_IsDetected()
    {
        var path = Write([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("héllo")]);
        var source = await reader.ReadAsync(path, CancellationToken.None);

        Assert.Equal("héllo", source.Text);
    }

    [Fact]
    public async Task InvalidUtf8_FallsBackToLegacyCodePage()
    {
        var path = Write([0x63, 0x61, 0x66, 0xE9]);
        var source = await reader.ReadAsync(path, CancellationToken.None);

        Assert.Equal("café", source.Text);
    }

    [Fact]
    public async Task FileOpenedByAnotherWriter_CanStillBeRead()
    {
        var path = Write(Encoding.UTF8.GetBytes("shared"));
        await using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        var source = await reader.ReadAsync(path, CancellationToken.None);

        Assert.Equal("shared", source.Text);
    }

    [Fact]
    public async Task OversizedFile_Throws()
    {
        var small = new DocumentReader(Encoding.UTF8, 4);
        var path = Write(Encoding.UTF8.GetBytes("too long"));

        await Assert.ThrowsAsync<DocumentTooLargeException>(() => small.ReadAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task FileJustOverTheLimit_NeverReadsAsTheLimitItself()
    {
        const int limit = 1024 * 1024;
        var path = Write(new byte[limit + 1]);

        var error = await Assert.ThrowsAsync<DocumentTooLargeException>(() => new DocumentReader(Encoding.UTF8, limit).ReadAsync(path, CancellationToken.None));

        Assert.Equal($"\"{Path.GetFileName(path)}\" is {1.1.ToString(System.Globalization.CultureInfo.CurrentCulture)} MB. Files up to 1 MB are supported.", error.Message);
    }

    [Fact]
    public async Task FileThatGrewAfterItsLengthWasRead_IsReadToItsEnd()
    {
        var content = Encoding.UTF8.GetBytes("# Title\n\nAppended while the file was being opened.");
        await using var stream = new MisreportedLengthStream(content, LengthBeforeGrowing);

        var bytes = await reader.ReadToEndAsync("grown.md", stream, CancellationToken.None);

        Assert.Equal(content, bytes.ToArray());
    }

    [Fact]
    public async Task FileThatShrankAfterItsLengthWasRead_IsReadToItsEnd()
    {
        var content = Encoding.UTF8.GetBytes("short");
        await using var stream = new MisreportedLengthStream(content, content.Length + BytesCutOff);

        var bytes = await reader.ReadToEndAsync("shrunk.md", stream, CancellationToken.None);

        Assert.Equal(content, bytes.ToArray());
    }

    [Fact]
    public async Task FileThatGrewPastTheLimitWhileBeingRead_Throws()
    {
        var small = new DocumentReader(Encoding.UTF8, SmallLimit);
        await using var stream = new MisreportedLengthStream(Encoding.UTF8.GetBytes("too long"), LengthBeforeGrowing);

        await Assert.ThrowsAsync<DocumentTooLargeException>(() => small.ReadToEndAsync("grown.md", stream, CancellationToken.None));
    }

    [Fact]
    public async Task Read_CompletesOffTheCallersSynchronizationContext()
    {
        var path = Write(Encoding.UTF8.GetBytes("# Title"));
        var previous = SynchronizationContext.Current;
        var context = new CountingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var source = await reader.ReadAsync(path, CancellationToken.None);
            Assert.Equal("# Title", source.Text);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        // Library code must not hop back to the caller's context between its own awaits.
        Assert.True(context.Posts <= 1, $"The reader posted {context.Posts} continuations to the caller's context.");
    }

    /// <summary>Reports a length other than its content's the first time it is asked, as a file does when an editor rewrites it while it is opened.</summary>
    private sealed class MisreportedLengthStream(byte[] content, long reportedLength) : MemoryStream(content)
    {
        private bool isLengthReported;

        public override long Length
        {
            get
            {
                if (isLengthReported)
                {
                    return base.Length;
                }

                isLengthReported = true;
                return reportedLength;
            }
        }
    }

    /// <summary>Runs posted work on the thread pool and counts it.</summary>
    private sealed class CountingSynchronizationContext : SynchronizationContext
    {
        private int posts;

        public int Posts => posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref posts);
            base.Post(d, state);
        }
    }
}
