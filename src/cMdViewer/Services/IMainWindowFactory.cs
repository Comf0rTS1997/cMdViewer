using cMdViewer.ViewModels;

namespace cMdViewer.Services;

public interface IMainWindowFactory
{
    /// <summary>Creates and shows a main window holding one empty tab, cascaded from the given window when there is one.</summary>
    MainWindowViewModel Create(MainWindowViewModel? cascadeFrom);
}
