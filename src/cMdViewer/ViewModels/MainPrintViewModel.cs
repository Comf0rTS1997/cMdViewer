using System.Globalization;
using System.IO;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

/// <summary>Renders a whole document into a reading surface of its own and opens the print preview there, for files too large to print from the reading view.</summary>
public sealed partial class MainPrintViewModel : ObservableObject, IDisposable
{
    private const string TitlePrefix = "Print";
    private const string TitleSeparator = " - ";
    private const string LoadingText = "Loading document…";
    private const string PreparingDocumentFormat = "Preparing document… {0}%";
    private const string PreparingPagesText = "Preparing pages…";
    private const string PreviewOpenText = "Print preview is open. Close this window when you are done.";
    private const string PreviewIncompleteText = "Print preview is open, but some content may be incomplete. Close this window when you are done.";
    private const string StoppedText = "Printing stopped.";
    private const string CancelText = "Cancel";
    private const string CloseText = "Close";
    private const string FailureFormat = "Could not prepare \"{0}\" for printing: {1}";
    private const string ViewClosedFormat = "The reading view closed unexpectedly ({0}).";
    private const string ViewStoppedFormat = "The reading view stopped unexpectedly ({0}). The document may be too large to print.";
    private const string ScriptErrorPrefix = "The reading view reported an error: ";
    private const string AlreadyStartedMessage = "The print view model already ran.";
    private const string Ellipsis = "…";
    private const int MaxReportedTextLength = 300;
    private const double PercentPerUnit = 100.0;
    private const double CompleteProgress = 1;

    // Every change reaches the progress bar, so steps too small to show are skipped.
    private const double ProgressStep = 0.001;

    /// <summary>How long the print view waits for the page to render its lazy blocks, since the page holds the whole document.</summary>
    public static readonly TimeSpan PagePreparationTimeout = TimeSpan.FromMinutes(5);

    private readonly ISettingsService settings;
    private readonly IDocumentReader reader;
    private readonly IMarkdownDocumentRenderer renderer;
    private readonly IMarkdownSurface surface;
    private readonly IThemeService theme;
    private readonly CancellationTokenSource cancellation = new();
    private string documentName = string.Empty;
    private bool isStarted;
    private bool isDisposed;
    private bool hasViewFailure;

    public MainPrintViewModel(
        ISettingsService settings,
        IDocumentReader reader,
        IMarkdownDocumentRenderer renderer,
        IMarkdownSurface surface,
        IThemeService theme)
    {
        this.settings = settings;
        this.reader = reader;
        this.renderer = renderer;
        this.surface = surface;
        this.theme = theme;
    }

    /// <summary>Raised when the user cancels or closes from the window, which then closes itself.</summary>
    public event EventHandler? CloseRequested;

    [ObservableProperty]
    public partial string WindowTitle { get; private set; } = AppIdentity.Name;

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    /// <summary>True while a phase with no measurable progress runs, such as reading the file.</summary>
    [ObservableProperty]
    public partial bool IsIndeterminate { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseButtonText))]
    public partial bool IsWorking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    public string CloseButtonText => IsWorking ? CancelText : CloseText;

    /// <summary>Loads the whole document and opens the print preview; failures are shown in the window, so the task never faults.</summary>
    public async Task RunAsync(string documentPath)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (isStarted)
        {
            throw new InvalidOperationException(AlreadyStartedMessage);
        }

        isStarted = true;
        documentName = Path.GetFileName(documentPath);
        WindowTitle = string.Join(TitleSeparator, TitlePrefix, documentName, AppIdentity.Name);
        SubscribeSurface();
        PushAppearance();
        var token = cancellation.Token;
        try
        {
            ShowIndeterminate(LoadingText);
            await StreamDocumentAsync(documentPath, token);
            Progress = CompleteProgress;
            ShowIndeterminate(PreparingPagesText);

            // The surface renders its lazy blocks first, then opens the preview, which nothing can recall.
            var isPrepared = await surface.PrintAsync(PagePreparationTimeout).WaitAsync(token);
            Finish(isPrepared ? PreviewOpenText : PreviewIncompleteText);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // The window closed, the user cancelled or the view failed, and each of those has already said what it needs to.
            return;
        }
        catch (Exception exception)
        {
            // User-operation boundary: every failure is shown in the window rather than lost in a dropped task.
            ReportFailure(exception);
        }
    }

    /// <summary>Reports a view that cannot show the document, such as a missing WebView2 runtime, and ends the load that would wait for it forever.</summary>
    public void ReportViewFailure(string message)
    {
        hasViewFailure = true;
        ErrorMessage = message;
        Finish(StoppedText);
        Cancel();
    }

    /// <summary>Stops the load, whether it is reading, rendering or waiting for the preview; harmless once nothing is running.</summary>
    public void Cancel()
    {
        if (!isDisposed)
        {
            cancellation.Cancel();
        }
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        UnsubscribeSurface();
        cancellation.Cancel();
        cancellation.Dispose();
    }

    [RelayCommand]
    private void Close()
    {
        Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Kept apart from the run so the decoded text, held only by the render in progress, is unreachable as soon as the stream ends.</summary>
    private async Task StreamDocumentAsync(string documentPath, CancellationToken token)
    {
        await using var sections = await StartRenderingAsync(documentPath, token);
        await surface.ShowDocumentAsync(documentPath, false, sections, OnSectionShown, token);
    }

    private async Task<SectionStream<MarkdownSection>> StartRenderingAsync(string documentPath, CancellationToken token)
    {
        var source = await reader.ReadAsync(documentPath, token);
        return SectionStreamer.Start(renderer.Render(source.Text, token), token);
    }

    private void OnSectionShown(MarkdownSection section)
    {
        if (section.Progress < CompleteProgress && section.Progress - Progress < ProgressStep)
        {
            return;
        }

        Progress = section.Progress;
        IsIndeterminate = false;
        StatusText = string.Format(CultureInfo.CurrentCulture, PreparingDocumentFormat, (int)(section.Progress * PercentPerUnit));
    }

    private void ShowIndeterminate(string status)
    {
        IsWorking = true;
        IsIndeterminate = true;
        StatusText = status;
    }

    private void Finish(string status)
    {
        IsWorking = false;
        IsIndeterminate = false;
        StatusText = status;
    }

    private void ReportFailure(Exception exception)
    {
        Finish(StoppedText);

        // A view that failed has already explained itself, which says more than the exception it caused.
        if (hasViewFailure)
        {
            return;
        }

        ErrorMessage = exception is SurfaceClosedException closed
            ? string.Format(CultureInfo.CurrentCulture, ViewClosedFormat, closed.Kind)
            : string.Format(CultureInfo.CurrentCulture, FailureFormat, documentName, exception.Message);
    }

    private void PushAppearance()
    {
        var current = settings.Current;
        surface.ApplyAppearance(new SurfaceAppearance(
            theme.IsDark,
            current.BodyFontFamily,
            current.CodeFontFamily,
            current.FontSize,
            theme.Accent,
            theme.Surface));
        surface.ZoomFactor = current.ZoomPercent / PercentPerUnit;
    }

    private void SubscribeSurface()
    {
        surface.ProcessFailed += OnSurfaceProcessFailed;
        surface.ScriptFailed += OnScriptFailed;
    }

    private void UnsubscribeSurface()
    {
        surface.ProcessFailed -= OnSurfaceProcessFailed;
        surface.ScriptFailed -= OnScriptFailed;
    }

    private void OnSurfaceProcessFailed(object? sender, SurfaceProcessFailure failure) =>
        ReportViewFailure(string.Format(CultureInfo.CurrentCulture, ViewStoppedFormat, failure.Kind));

    private void OnScriptFailed(object? sender, string message) => ErrorMessage = ScriptErrorPrefix + Truncate(message);

    private static string Truncate(string text) =>
        text.Length <= MaxReportedTextLength ? text : string.Concat(text.AsSpan(0, MaxReportedTextLength), Ellipsis);
}
