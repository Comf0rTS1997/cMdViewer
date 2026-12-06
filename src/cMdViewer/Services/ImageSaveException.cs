using System.IO;

namespace cMdViewer.Services;

/// <summary>An image that could not be saved for a reason of its own, such as a source that cannot be read or is too large.</summary>
public sealed class ImageSaveException : IOException
{
    public ImageSaveException(string message)
        : base(message)
    {
    }

    public ImageSaveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
