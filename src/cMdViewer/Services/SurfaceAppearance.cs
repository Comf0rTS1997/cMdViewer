using System.Windows.Media;

namespace cMdViewer.Services;

/// <summary>Everything the reading surface needs to match the app theme and the user's font choices.</summary>
public sealed record SurfaceAppearance(bool IsDark, string BodyFont, string CodeFont, double FontSize, Color Accent, Color Background);
