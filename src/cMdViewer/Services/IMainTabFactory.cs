using cMdViewer.ViewModels;

namespace cMdViewer.Services;

public interface IMainTabFactory
{
    /// <summary>Creates an initialized, empty tab with its own reading surface, history and view.</summary>
    MainTab Create();
}
