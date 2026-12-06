namespace cMdViewer.Core.Editing;

/// <summary>Everything the editor needs to match the app theme and the user's font choices; colors are 0xAARRGGBB.</summary>
public sealed record EditorAppearance(bool IsDark, string FontFamily, double FontSize, uint BackgroundArgb, uint AccentArgb);
