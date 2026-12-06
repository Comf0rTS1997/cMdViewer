using System.Globalization;
using System.IO;
using System.Windows;
using cMdViewer.Core.Documents;
using MessageBox = System.Windows.MessageBox;

namespace cMdViewer.Services;

/// <summary>Asks in a message box over the window the user is working in, with "No" as the default answer.</summary>
public sealed class MainPrintConfirmation : IMainPrintConfirmation
{
    private const string MessageFormat = "Printing renders every page of this large file{0}. It can take several minutes and use several GB of memory. Continue?";
    private const string SizeFormat = " ({0})";

    public bool Confirm(Window? owner, string documentPath)
    {
        var message = BuildMessage(ReadSize(documentPath));
        var result = owner is null
            ? MessageBox.Show(message, AppIdentity.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(owner, message, AppIdentity.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }

    /// <summary>The size is left out when the file is gone, because the print window reports that failure itself.</summary>
    public static string BuildMessage(long? sizeInBytes)
    {
        var size = sizeInBytes is { } bytes ? string.Format(CultureInfo.CurrentCulture, SizeFormat, FileSizeFormatter.Format(bytes)) : string.Empty;
        return string.Format(CultureInfo.CurrentCulture, MessageFormat, size);
    }

    private static long? ReadSize(string documentPath)
    {
        var file = new FileInfo(documentPath);
        return file.Exists ? file.Length : null;
    }
}
