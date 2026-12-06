namespace cMdViewer.Services;

/// <summary>What the page asks to save when its reader picks "Save as" over a diagram or an image.</summary>
/// <param name="Name">The name the page suggests, such as the image's own file name.</param>
/// <param name="Svg">A diagram as standalone SVG, or null for an image.</param>
/// <param name="PngBase64">The diagram drawn as a PNG, or null when the page could not draw it or the request is an image.</param>
/// <param name="Url">Where an image comes from, as the page shows it.</param>
/// <param name="LocalPath">The file behind an image the page loads from a local drive, which the host maps to the page.</param>
public sealed record ImageSaveRequest(string Name, string? Svg, string? PngBase64, string? Url, string? LocalPath);
