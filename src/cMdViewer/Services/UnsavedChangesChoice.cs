namespace cMdViewer.Services;

/// <summary>What the user wants done with edits that are not saved yet.</summary>
public enum UnsavedChangesChoice
{
    // Cancel comes first so a prompt that could not be shown counts as a cancel and never as a save.
    Cancel,
    Save,
    Discard,
}
