namespace cMdViewer.Services;

public interface IFontCatalog
{
    IReadOnlyList<string> BodyFonts { get; }

    IReadOnlyList<string> MonospaceFonts { get; }

    /// <summary>Builds both lists in the background, so the first Settings window opens without waiting for the font scan.</summary>
    Task WarmUpAsync();
}
