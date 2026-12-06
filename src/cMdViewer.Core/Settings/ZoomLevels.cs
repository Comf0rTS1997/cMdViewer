namespace cMdViewer.Core.Settings;

/// <summary>The zoom percentages offered by the zoom commands and Ctrl+wheel.</summary>
public static class ZoomLevels
{
    public static IReadOnlyList<int> Steps { get; } = [30, 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400, 500];

    public static int Next(int current) => Steps.FirstOrDefault(step => step > current, Steps[^1]);

    public static int Previous(int current) => Steps.LastOrDefault(step => step < current, Steps[0]);
}
