namespace cMdViewer.Services;

/// <summary>A browser process behind the reading surface failed; IsReloading is true when the surface reloads the viewer by itself.</summary>
public sealed record SurfaceProcessFailure(string Kind, bool IsReloading);
