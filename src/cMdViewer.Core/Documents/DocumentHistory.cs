namespace cMdViewer.Core.Documents;

/// <summary>Back/forward trail of the documents the user has opened.</summary>
public sealed class DocumentHistory
{
    private const int MaxEntries = 50;

    private readonly List<string> entries = [];
    private int index = -1;

    public string? Current => index >= 0 ? entries[index] : null;

    public bool CanGoBack => index > 0;

    public bool CanGoForward => index >= 0 && index < entries.Count - 1;

    /// <summary>The entry <see cref="GoBack"/> would move to, without moving.</summary>
    public string? BackTarget => CanGoBack ? entries[index - 1] : null;

    /// <summary>The entry <see cref="GoForward"/> would move to, without moving.</summary>
    public string? ForwardTarget => CanGoForward ? entries[index + 1] : null;

    public void Visit(string path)
    {
        if (string.Equals(Current, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        entries.RemoveRange(index + 1, entries.Count - index - 1);
        entries.Add(path);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveAt(0);
        }

        index = entries.Count - 1;
    }

    public string? GoBack() => CanGoBack ? entries[--index] : null;

    public string? GoForward() => CanGoForward ? entries[++index] : null;
}
