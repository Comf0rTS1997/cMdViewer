using System.IO;
using System.Text;

namespace cMdViewer.Services;

/// <summary>Writes a diagram from what the page sent and an image from the disk or the page itself, each to a temporary file first so a failure never leaves half a picture; it never reaches the network.</summary>
public sealed class ImageSaveService : IImageSaveService
{
    private const int CopyBufferSize = 81920;
    private const string DefaultName = "image";
    private const string SvgExtension = ".svg";
    private const string PngExtension = ".png";
    private const string SvgFilter = "SVG image (*.svg)|*.svg";
    private const string PngFilter = "PNG image (*.png)|*.png";
    private const string AllFilesFilter = "All files (*.*)|*.*";
    private const string DataPrefix = "data:";
    private const string Base64Marker = ";base64";
    private const string ImageMimePrefix = "image/";
    private const string TemporaryExtension = ".tmp";
    private const string NotSavable = "This image cannot be saved.";
    private const string InvalidData = "The image data is not valid.";

    private static readonly Dictionary<string, string> MimeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["png"] = ".png",
        ["jpeg"] = ".jpg",
        ["gif"] = ".gif",
        ["webp"] = ".webp",
        ["bmp"] = ".bmp",
        ["svg+xml"] = ".svg",
    };

    public ImageSavePlan Plan(ImageSaveRequest request)
    {
        var name = SafeName(request.Name);
        if (request.Svg is not null)
        {
            var filter = request.PngBase64 is null ? SvgFilter : $"{SvgFilter}|{PngFilter}";
            return new ImageSavePlan(Path.ChangeExtension(name, SvgExtension), filter);
        }

        var extension = Path.GetExtension(name);
        if (extension.Length == 0 && request.Url is { } url && url.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
        {
            extension = ExtensionOfDataUrl(url);
            name += extension;
        }

        return new ImageSavePlan(name, extension.Length == 0 ? AllFilesFilter : $"{extension[1..].ToUpperInvariant()} image (*{extension})|*{extension}|{AllFilesFilter}");
    }

    public async Task SaveAsync(ImageSaveRequest request, string path, CancellationToken cancellationToken)
    {
        try
        {
            if (request.Svg is not null)
            {
                await SaveDiagramAsync(request, path, cancellationToken);
                return;
            }

            await SaveImageAsync(request, path, cancellationToken);
        }
        catch (FormatException exception)
        {
            throw new ImageSaveException(InvalidData, exception);
        }
    }

    private static Task SaveDiagramAsync(ImageSaveRequest request, string path, CancellationToken cancellationToken)
    {
        var wantsPng = request.PngBase64 is not null && string.Equals(Path.GetExtension(path), PngExtension, StringComparison.OrdinalIgnoreCase);
        var bytes = wantsPng ? Convert.FromBase64String(request.PngBase64!) : new UTF8Encoding(false).GetBytes(request.Svg!);
        return WriteAsync(path, output => output.WriteAsync(bytes, cancellationToken).AsTask(), cancellationToken);
    }

    private static Task SaveImageAsync(ImageSaveRequest request, string path, CancellationToken cancellationToken)
    {
        if (request.LocalPath is { } local)
        {
            return CopyLocalAsync(local, path, cancellationToken);
        }

        if (request.Url is not { } url)
        {
            throw new ImageSaveException(NotSavable);
        }

        if (url.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var bytes = DecodeDataUrl(url);
            return WriteAsync(path, output => output.WriteAsync(bytes, cancellationToken).AsTask(), cancellationToken);
        }

        // An image on the web is never fetched, because the viewer makes no network connection of its own.
        throw new ImageSaveException(NotSavable);
    }

    private static async Task CopyLocalAsync(string source, string path, CancellationToken cancellationToken)
    {
        // Saving a file onto itself would empty it before it was read.
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, CopyBufferSize, true);
        await WriteAsync(path, output => input.CopyToAsync(output, CopyBufferSize, cancellationToken), cancellationToken);
    }

    private static async Task WriteAsync(string path, Func<Stream, Task> write, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}{TemporaryExtension}");
        try
        {
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, true))
            {
                await write(output);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, true);
        }
        catch
        {
            File.Delete(temporaryPath);
            throw;
        }
    }

    private static byte[] DecodeDataUrl(string url)
    {
        var comma = url.IndexOf(',');
        if (comma < 0)
        {
            throw new ImageSaveException(InvalidData);
        }

        var payload = Uri.UnescapeDataString(url[(comma + 1)..]);
        return url[..comma].EndsWith(Base64Marker, StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(payload);
    }

    private static string ExtensionOfDataUrl(string url)
    {
        var comma = url.IndexOf(',');
        var mime = (comma < 0 ? url[DataPrefix.Length..] : url[DataPrefix.Length..comma]).Split(';')[0];
        return mime.StartsWith(ImageMimePrefix, StringComparison.OrdinalIgnoreCase) && MimeExtensions.TryGetValue(mime[ImageMimePrefix.Length..], out var extension)
            ? extension
            : string.Empty;
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(character => invalid.Contains(character) ? '_' : character)).Trim();
        return safe.Length == 0 ? DefaultName : safe;
    }
}
