using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace cMdViewer.Services;

/// <summary>Lists installed font families and picks out the fixed-width ones for code.</summary>
public sealed class FontCatalog : IFontCatalog
{
    private const string NarrowSample = "iiiiiiii";
    private const string WideSample = "WWWWWWWW";
    private const double MeasureSize = 16;
    private const double WidthTolerance = 0.01;
    private const string WarmUpThreadName = "Font catalog warm-up";

    // Both samples are measured at the same scale, so any pixels-per-DIP value gives the same comparison.
    private const double PixelsPerDip = 1.0;

    private static readonly XmlLanguage EnglishUs = XmlLanguage.GetLanguage("en-us");

    // PublicationOnly never caches a failure, so a warm-up that hit a broken font leaves Settings free to scan again.
    private readonly Lazy<IReadOnlyList<string>> bodyFonts = new(LoadFamilies, LazyThreadSafetyMode.PublicationOnly);
    private readonly Lazy<IReadOnlyList<string>> monospaceFonts;

    public FontCatalog()
    {
        monospaceFonts = new Lazy<IReadOnlyList<string>>(() => bodyFonts.Value.Where(IsMonospace).ToList(), LazyThreadSafetyMode.PublicationOnly);
    }

    public IReadOnlyList<string> BodyFonts => bodyFonts.Value;

    public IReadOnlyList<string> MonospaceFonts => monospaceFonts.Value;

    /// <summary>A short-lived thread rather than the pool, because text measuring gives its thread a WPF dispatcher.</summary>
    public Task WarmUpAsync()
    {
        var warmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => WarmUp(warmed))
        {
            IsBackground = true,
            Name = WarmUpThreadName,
            Priority = ThreadPriority.BelowNormal,
        };

        thread.Start();
        return warmed.Task;
    }

    private void WarmUp(TaskCompletionSource warmed)
    {
        try
        {
            _ = MonospaceFonts;
            warmed.SetResult();
        }
        catch (Exception exception)
        {
            // Handed to the awaiting caller, which reports it like any other startup failure.
            warmed.SetException(exception);
        }
    }

    private static IReadOnlyList<string> LoadFamilies() =>
        Fonts.SystemFontFamilies
            .Select(family => family.FamilyNames.TryGetValue(EnglishUs, out var name) ? name : family.Source)
            .Where(name => !string.IsNullOrWhiteSpace(name) && !name.StartsWith('@'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static bool IsMonospace(string family)
    {
        var typeface = new Typeface(family);
        if (!typeface.TryGetGlyphTypeface(out _))
        {
            return false;
        }

        return Math.Abs(Measure(typeface, NarrowSample) - Measure(typeface, WideSample)) < WidthTolerance;
    }

    private static double Measure(Typeface typeface, string text) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, MeasureSize, Brushes.Black, PixelsPerDip).WidthIncludingTrailingWhitespace;
}
