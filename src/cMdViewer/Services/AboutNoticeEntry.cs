namespace cMdViewer.Services;

/// <summary>One row of the embedded list of third-party notices, before its license text is read.</summary>
internal sealed record AboutNoticeEntry(string Name, string Summary, string License, string Link, string? Note, string File);
