using System.Windows.Input;
using cMdViewer.ViewModels;
using Wpf.Ui.Controls;

namespace cMdViewer.Views;

public sealed partial class AboutWindow : FluentWindow
{
    public AboutWindow(AboutViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }

    // Esc closes the window, as it does in Settings.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        Close();
    }
}
