namespace cMdViewer.Core.Rendering;

/// <summary>Converts Markdown text into HTML sections.</summary>
public interface IMarkdownDocumentRenderer
{
    /// <summary>Sections are parsed and rendered lazily as the result is enumerated, so large documents stream and never sit in memory as one tree.</summary>
    IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken);

    /// <summary>Indexes a very large document so its chunks can be rendered one at a time, on demand, with the heading ids <see cref="Render"/> would give them.</summary>
    MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken);
}
