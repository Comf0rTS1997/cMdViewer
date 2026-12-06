using cMdViewer.Core.Documents;
using Microsoft.Win32;

namespace cMdViewer.Services;

public sealed class FileDialogService : IFileDialogService
{
    public string? PickMarkdownFile()
    {
        var patterns = string.Join(';', DocumentFileTypes.MarkdownExtensions.Select(extension => "*" + extension));
        var dialog = new OpenFileDialog
        {
            Title = "Open Markdown file",
            Filter = $"Markdown files ({patterns})|{patterns}|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickSaveFile(string title, string fileName, string filter)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = fileName,
            Filter = filter,
            AddExtension = true,
            OverwritePrompt = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
