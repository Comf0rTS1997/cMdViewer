using System.IO;

namespace cMdViewer.Services;

public sealed class FileProbe : IFileProbe
{
    public bool FileExists(string path) => File.Exists(path);
}
