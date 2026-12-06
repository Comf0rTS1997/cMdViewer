using System.Globalization;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace cMdViewer.Services;

/// <summary>Asks in a message box over the window the user is working in.</summary>
public sealed class UnsavedChangesPrompt : IUnsavedChangesPrompt
{
    private const string SaveQuestionFormat = "Do you want to save the changes to \"{0}\"?";
    private const string DiscardQuestionFormat = "Discard the changes to \"{0}\" and reload it from disk?";

    public UnsavedChangesChoice AskSave(string documentName)
    {
        var message = string.Format(CultureInfo.CurrentCulture, SaveQuestionFormat, documentName);
        var result = Show(message, MessageBoxButton.YesNoCancel, MessageBoxResult.Yes);
        return result switch
        {
            MessageBoxResult.Yes => UnsavedChangesChoice.Save,
            MessageBoxResult.No => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel,
        };
    }

    public bool ConfirmDiscard(string documentName)
    {
        var message = string.Format(CultureInfo.CurrentCulture, DiscardQuestionFormat, documentName);
        return Show(message, MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private static MessageBoxResult Show(string message, MessageBoxButton buttons, MessageBoxResult defaultResult)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);
        return owner is null
            ? MessageBox.Show(message, AppIdentity.Name, buttons, MessageBoxImage.Warning, defaultResult)
            : MessageBox.Show(owner, message, AppIdentity.Name, buttons, MessageBoxImage.Warning, defaultResult);
    }
}
