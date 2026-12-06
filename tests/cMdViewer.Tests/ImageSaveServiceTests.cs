using System.Text;
using cMdViewer.Services;

namespace cMdViewer.Tests;

public sealed class ImageSaveServiceTests : IDisposable
{
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03];

    private readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "cmdviewer-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(directory, true);

    private static ImageSaveService CreateService() => new();

    private string PathOf(string name) => Path.Combine(directory, name);

    private static ImageSaveRequest Diagram(string? png) => new("mermaid-diagram", "<svg xmlns=\"http://www.w3.org/2000/svg\"><text>é</text></svg>", png, null, null);

    private static ImageSaveRequest Picture(string name, string? url, string? localPath) => new(name, null, null, url, localPath);

    [Fact]
    public void ADiagram_IsOfferedAsSvg_AndAsPngWhenThePageCouldDrawOne()
    {
        var service = CreateService();

        Assert.Equal(new ImageSavePlan("mermaid-diagram.svg", "SVG image (*.svg)|*.svg"), service.Plan(Diagram(null)));
        Assert.Equal(
            new ImageSavePlan("mermaid-diagram.svg", "SVG image (*.svg)|*.svg|PNG image (*.png)|*.png"),
            service.Plan(Diagram(Convert.ToBase64String(PngBytes))));
    }

    [Fact]
    public void AnImage_IsOfferedInItsOwnFormat_UnderItsOwnName()
    {
        var plan = CreateService().Plan(Picture("photo.jpg", "https://example.com/photo.jpg", null));

        Assert.Equal("photo.jpg", plan.FileName);
        Assert.Equal("JPG image (*.jpg)|*.jpg|All files (*.*)|*.*", plan.Filter);
    }

    [Theory]
    [InlineData("data:image/png;base64,AAAA", "image.png")]
    [InlineData("data:image/jpeg;base64,AAAA", "image.jpg")]
    [InlineData("data:image/svg+xml;utf8,%3Csvg%2F%3E", "image.svg")]
    public void AnImageFromADataUrl_TakesItsExtensionFromItsType(string url, string fileName) =>
        Assert.Equal(fileName, CreateService().Plan(Picture("image", url, null)).FileName);

    [Fact]
    public void AnImageWithNoKnownFormat_IsOfferedAsAnyFile()
    {
        var plan = CreateService().Plan(Picture("download", "https://example.com/download", null));

        Assert.Equal("download", plan.FileName);
        Assert.Equal("All files (*.*)|*.*", plan.Filter);
    }

    [Theory]
    [InlineData("a:b?.png", "a_b_.png")]
    [InlineData("   ", "image")]
    [InlineData("", "image")]
    public void ASuggestedName_NeverHoldsACharacterAFileNameCannot(string name, string expected) =>
        Assert.Equal(expected, CreateService().Plan(Picture(name, "https://example.com/x", null)).FileName);

    [Fact]
    public async Task ADiagram_IsWrittenAsUtf8Svg_ByDefault()
    {
        var path = PathOf("diagram.svg");

        await CreateService().SaveAsync(Diagram(Convert.ToBase64String(PngBytes)), path, CancellationToken.None);

        Assert.Equal(Diagram(null).Svg, File.ReadAllText(path, new UTF8Encoding(false, true)));
        Assert.NotEqual(Encoding.UTF8.GetPreamble(), File.ReadAllBytes(path)[..3]);
    }

    [Fact]
    public async Task ADiagram_IsWrittenAsPng_WhenThePathSaysSo()
    {
        var path = PathOf("diagram.PNG");

        await CreateService().SaveAsync(Diagram(Convert.ToBase64String(PngBytes)), path, CancellationToken.None);

        Assert.Equal(PngBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ADiagramWithNoPng_IsWrittenAsSvg_EvenToAPngPath()
    {
        var path = PathOf("diagram.png");

        await CreateService().SaveAsync(Diagram(null), path, CancellationToken.None);

        Assert.Equal(Diagram(null).Svg, File.ReadAllText(path));
    }

    [Fact]
    public async Task ALocalImage_IsCopiedByteForByte()
    {
        var source = PathOf("source.png");
        File.WriteAllBytes(source, PngBytes);
        var path = PathOf("copy.png");

        await CreateService().SaveAsync(Picture("source.png", "https://drive-c.local/source.png", source), path, CancellationToken.None);

        Assert.Equal(PngBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ALocalImage_SavedOntoItself_IsLeftAlone()
    {
        var source = PathOf("source.png");
        File.WriteAllBytes(source, PngBytes);

        await CreateService().SaveAsync(Picture("source.png", null, source), source.ToUpperInvariant(), CancellationToken.None);

        Assert.Equal(PngBytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task ALocalImageThatIsGone_FailsLikeAnyOtherSaveThatDidNotHappen()
    {
        var path = PathOf("copy.png");

        await Assert.ThrowsAnyAsync<IOException>(() =>
            CreateService().SaveAsync(Picture("gone.png", null, PathOf("gone.png")), path, CancellationToken.None));

        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task ADataUrl_IsDecoded()
    {
        var path = PathOf("inline.png");

        await CreateService().SaveAsync(Picture("image", "data:image/png;base64," + Convert.ToBase64String(PngBytes), null), path, CancellationToken.None);

        Assert.Equal(PngBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task AnUnescapedTextDataUrl_IsDecoded()
    {
        var path = PathOf("inline.svg");

        await CreateService().SaveAsync(Picture("image", "data:image/svg+xml;utf8,%3Csvg%2F%3E", null), path, CancellationToken.None);

        Assert.Equal("<svg/>", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("data:image/png;base64,!!!not base64!!!")]
    [InlineData("data:image/png")]
    public async Task ABrokenDataUrl_FailsWithoutWritingAnything(string url)
    {
        var path = PathOf("inline.png");

        await Assert.ThrowsAnyAsync<IOException>(() => CreateService().SaveAsync(Picture("image", url, null), path, CancellationToken.None));

        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Theory]
    [InlineData("https://example.com/pic.png")]
    [InlineData("http://example.com/pic.png")]
    [InlineData("blob:https://app.example/1234")]
    [InlineData("file:///C:/pic.png")]
    [InlineData("ftp://example.com/pic.png")]
    public async Task AnImageFromAnythingElse_IsRefused_AndNeverFetched(string url)
    {
        var path = PathOf("other.png");

        var failure = await Assert.ThrowsAsync<ImageSaveException>(() => CreateService().SaveAsync(Picture("pic.png", url, null), path, CancellationToken.None));

        Assert.Contains("cannot be saved", failure.Message);
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task AnImageWithNoSourceAtAll_IsRefused()
    {
        await Assert.ThrowsAsync<ImageSaveException>(() => CreateService().SaveAsync(Picture("pic.png", null, null), PathOf("x.png"), CancellationToken.None));
    }

    [Fact]
    public async Task Saving_OverAnExistingFile_ReplacesIt()
    {
        var path = PathOf("diagram.svg");
        File.WriteAllText(path, "old and longer than the new one, which is why it must be replaced and not overwritten in place");

        await CreateService().SaveAsync(Diagram(null), path, CancellationToken.None);

        Assert.Equal(Diagram(null).Svg, File.ReadAllText(path));
    }
}
