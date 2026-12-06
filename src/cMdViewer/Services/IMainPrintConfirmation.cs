using System.Windows;

namespace cMdViewer.Services;

/// <summary>Asks the user whether a very large document may really be rendered in full for printing.</summary>
public interface IMainPrintConfirmation
{
    bool Confirm(Window? owner, string documentPath);
}
