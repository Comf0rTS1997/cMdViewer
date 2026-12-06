using System.Globalization;

namespace cMdViewer.Core.Documents;

public static class FileSizeFormatter
{
    private const int UnitStep = 1024;

    private static readonly string[] Units = ["B", "KB", "MB", "GB"];

    public static string Format(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= UnitStep && unit < Units.Length - 1)
        {
            value /= UnitStep;
            unit++;
        }

        var format = unit == 0 ? "0" : "0.#";
        return $"{value.ToString(format, CultureInfo.CurrentCulture)} {Units[unit]}";
    }
}
