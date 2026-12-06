namespace cMdViewer.Services;

public interface IWindowService
{
    void ShowSettings();

    void ShowAbout();

    /// <summary>Asks for confirmation, then renders the whole document in a window of its own and opens the print preview there; returns when that window closes.</summary>
    void ShowPrintWindow(string documentPath);
}
