namespace cMdViewer.Core.Settings;

/// <summary>User preferences persisted between sessions.</summary>
public sealed record AppSettings
{
    public const double MinFontSize = 10;
    public const double MaxFontSize = 32;
    public const int MinZoomPercent = 30;
    public const int MaxZoomPercent = 500;
    public const int DefaultZoomPercent = 100;
    public const int MaxRecentFiles = 12;
    public const double MinWindowWidth = 720;
    public const double MinWindowHeight = 480;

    public ThemeMode Theme { get; init; } = ThemeMode.System;

    public bool RegisterFileAssociations { get; init; } = true;

    public OpenMode OpenMode { get; init; } = OpenMode.NewWindow;

    public DocumentViewMode DefaultViewMode { get; init; } = DocumentViewMode.Render;

    public bool ShowLineNumbers { get; init; } = true;

    public string BodyFontFamily { get; init; } = "Segoe UI Variable Text";

    public string CodeFontFamily { get; init; } = "Cascadia Code";

    public double FontSize { get; init; } = 16;

    public int ZoomPercent { get; init; } = DefaultZoomPercent;

    public bool ShowOutline { get; init; } = true;

    public double WindowWidth { get; init; } = 1100;

    public double WindowHeight { get; init; } = 760;

    public bool IsMaximized { get; init; }

    public IReadOnlyList<string> RecentFiles { get; init; } = [];

    /// <summary>When off, opened files are not remembered and the list is not offered; what was remembered stays until it is cleared.</summary>
    public bool RecentFilesEnabled { get; init; } = true;

    public bool Equals(AppSettings? other) =>
        other is not null
        && Theme == other.Theme
        && RegisterFileAssociations == other.RegisterFileAssociations
        && OpenMode == other.OpenMode
        && DefaultViewMode == other.DefaultViewMode
        && ShowLineNumbers == other.ShowLineNumbers
        && BodyFontFamily == other.BodyFontFamily
        && CodeFontFamily == other.CodeFontFamily
        && FontSize.Equals(other.FontSize)
        && ZoomPercent == other.ZoomPercent
        && ShowOutline == other.ShowOutline
        && WindowWidth.Equals(other.WindowWidth)
        && WindowHeight.Equals(other.WindowHeight)
        && IsMaximized == other.IsMaximized
        && RecentFiles.SequenceEqual(other.RecentFiles)
        && RecentFilesEnabled == other.RecentFilesEnabled;

    public override int GetHashCode() => HashCode.Combine(Theme, RegisterFileAssociations, BodyFontFamily, CodeFontFamily, FontSize, ZoomPercent, ShowOutline, RecentFiles.Count);

    public AppSettings WithRecentFile(string path) => !RecentFilesEnabled ? this : this with
    {
        RecentFiles = RecentFiles
            .Where(existing => !string.Equals(existing, path, StringComparison.OrdinalIgnoreCase))
            .Prepend(path)
            .Take(MaxRecentFiles)
            .ToArray(),
    };

    public AppSettings WithoutRecentFiles() => this with { RecentFiles = [] };

    public AppSettings WithoutRecentFile(string path) => this with
    {
        RecentFiles = RecentFiles
            .Where(existing => !string.Equals(existing, path, StringComparison.OrdinalIgnoreCase))
            .ToArray(),
    };

    /// <summary>Returns a copy with every value clamped to its supported range.</summary>
    public AppSettings Normalize() => this with
    {
        FontSize = Math.Clamp(FontSize, MinFontSize, MaxFontSize),
        ZoomPercent = Math.Clamp(ZoomPercent, MinZoomPercent, MaxZoomPercent),
        BodyFontFamily = string.IsNullOrWhiteSpace(BodyFontFamily) ? new AppSettings().BodyFontFamily : BodyFontFamily,
        CodeFontFamily = string.IsNullOrWhiteSpace(CodeFontFamily) ? new AppSettings().CodeFontFamily : CodeFontFamily,
        RecentFiles = (RecentFiles ?? []).Take(MaxRecentFiles).ToArray(),
        WindowWidth = Math.Max(WindowWidth, MinWindowWidth),
        WindowHeight = Math.Max(WindowHeight, MinWindowHeight),
    };
}
