using System.Windows.Media;

namespace cMdViewer.Services;

public interface IThemeService
{
    bool IsDark { get; }

    Color Accent { get; }

    /// <summary>Background color of the reading surface for the current theme.</summary>
    Color Surface { get; }

    event EventHandler? Changed;

    void Start();
}
