using System.Globalization;
using System.IO;
using cMdViewer.Services;

namespace cMdViewer.ViewModels;

/// <summary>"Save as" over a diagram or an image in the page: where to save it, then the save.</summary>
public sealed partial class MainViewModel
{
    private const string SaveImageTitle = "Save as";
    private const string SaveImageFailedFormat = "Could not save the image: {0}";

    // The task reports its own failures, so the event handler can drop it.
    private void OnImageSaveRequested(object? sender, ImageSaveRequest request) => _ = SaveImageAsync(request);

    private async Task SaveImageAsync(ImageSaveRequest request)
    {
        var plan = images.Plan(request);
        var path = await ShowModalAsync(() => dialogs.PickSaveFile(SaveImageTitle, plan.FileName, plan.Filter));
        if (path is null)
        {
            return;
        }

        try
        {
            await images.SaveAsync(request, path, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, SaveImageFailedFormat, exception.Message);
        }
    }
}
