using System.Globalization;
using System.Windows;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using Microsoft.Web.WebView2.Core;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace cMdViewer.Views;

/// <summary>Prepares one document for printing; code here only wires window events to its view model and reading surface.</summary>
public partial class MainPrintWindow : FluentWindow
{
    private const string WebViewRuntimeMissingMessage =
        "Microsoft Edge WebView2 Runtime is required: https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    private const string ViewStartFailureFormat = "The reading view could not start: {0}";

    private readonly MainPrintViewModel viewModel;
    private readonly MarkdownSurface surface;
    private bool isClosed;

    public MainPrintWindow(MainPrintViewModel viewModel, MarkdownSurface surface)
    {
        this.viewModel = viewModel;
        this.surface = surface;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += OnCloseRequested;

        // WebView2 can start as soon as it has a window, so the attach overlaps the first layout.
        PresentationSource.AddSourceChangedHandler(WebView, OnWebViewSourceChanged);
    }

    protected override void OnClosed(EventArgs e)
    {
        isClosed = true;
        viewModel.CloseRequested -= OnCloseRequested;
        PresentationSource.RemoveSourceChangedHandler(WebView, OnWebViewSourceChanged);
        viewModel.Cancel();
        surface.Detach();
        WebView.Dispose();
        base.OnClosed(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private async void OnWebViewSourceChanged(object sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null)
        {
            return;
        }

        PresentationSource.RemoveSourceChangedHandler(WebView, OnWebViewSourceChanged);
        try
        {
            await surface.AttachAsync(WebView);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            viewModel.ReportViewFailure(WebViewRuntimeMissingMessage);
        }
        catch (Exception) when (isClosed)
        {
            // The window closed while its reading surface was starting, so there is nothing left to attach or report.
            return;
        }
        catch (Exception exception)
        {
            // User-operation boundary: the load would wait for this view forever, so the failure is shown and the load ends.
            viewModel.ReportViewFailure(string.Format(CultureInfo.CurrentCulture, ViewStartFailureFormat, exception.Message));
        }
    }
}
