namespace cMdViewer.Core.Editing;

/// <summary>Size limits of editing, shared by the host and the editor so they never disagree.</summary>
public static class EditorLimits
{
    /// <summary>Documents with more characters than this open for reading only, because every edit renders the preview again and the editor holds the text a second time.</summary>
    public const int MaxEditableChars = 10 * 1024 * 1024;
}
