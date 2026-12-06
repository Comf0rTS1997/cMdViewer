namespace cMdViewer.Services;

/// <summary>Looks files up on disk; a lookup of a network path already contacts its server.</summary>
public interface IFileProbe
{
    bool FileExists(string path);
}
