namespace cMdViewer.Services;

public interface IFileDialogService
{
    string? PickMarkdownFile();

    /// <summary>Asks where to save a file; null when the user cancelled. The filter is the dialog's "name|pattern|name|pattern" list.</summary>
    string? PickSaveFile(string title, string fileName, string filter);
}
