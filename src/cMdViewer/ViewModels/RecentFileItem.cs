using System.Windows.Input;

namespace cMdViewer.ViewModels;

/// <summary>One entry of the recent files menu, which carries the command that opens it because a submenu's items cannot reach the window's view model themselves.</summary>
public sealed record RecentFileItem(string Path, ICommand OpenCommand)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
}
