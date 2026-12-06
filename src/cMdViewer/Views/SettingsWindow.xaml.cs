using System.Windows.Input;
using cMdViewer.ViewModels;
using Wpf.Ui.Controls;

namespace cMdViewer.Views;

public sealed partial class SettingsWindow : FluentWindow
{
    public SettingsWindow(SettingsViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }

    // Bubbling KeyDown lets an open drop-down consume Esc before it closes the window.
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
