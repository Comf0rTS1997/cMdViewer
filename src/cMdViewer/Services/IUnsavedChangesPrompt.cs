namespace cMdViewer.Services;

/// <summary>Asks the user what to do with edits that are about to be lost.</summary>
public interface IUnsavedChangesPrompt
{
    UnsavedChangesChoice AskSave(string documentName);

    /// <summary>True when the user agrees to throw the edits away.</summary>
    bool ConfirmDiscard(string documentName);
}
