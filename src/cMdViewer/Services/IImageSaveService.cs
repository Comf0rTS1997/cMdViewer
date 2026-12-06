namespace cMdViewer.Services;

/// <summary>Saves a diagram or an image the reader picked in the page.</summary>
public interface IImageSaveService
{
    ImageSavePlan Plan(ImageSaveRequest request);

    /// <summary>Writes the picture to the path, as a PNG when the path says so and a diagram has one, and fails with an <see cref="System.IO.IOException"/> when it cannot.</summary>
    Task SaveAsync(ImageSaveRequest request, string path, CancellationToken cancellationToken);
}
