namespace cMdViewer.Services;

/// <summary>One license the About window shows: the software it covers, what that software does here, and the full text.</summary>
public sealed record AboutNotice(string Name, string Summary, string License, Uri? Link, string Note, string Text)
{
    public bool HasLink => Link is not null;

    public bool HasNote => Note.Length > 0;

    /// <summary>The link without its scheme, which is how a person reads an address.</summary>
    public string LinkText => Link is null ? string.Empty : Link.Host + Link.AbsolutePath.TrimEnd('/');
}
