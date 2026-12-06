namespace cMdViewer.Services;

/// <summary>Messages sent to the page; property names become the camelCase JSON the scripts read.</summary>
internal static class MarkdownSurfaceMessages
{
    public const string ReadyType = "ready";
    public const string SectionAckType = "sectionAck";
    public const string RenderedType = "rendered";
    public const string ActiveHeadingType = "activeHeading";
    public const string ZoomType = "zoom";
    public const string ShortcutType = "shortcut";
    public const string LinkType = "link";
    public const string ErrorType = "error";
    public const string PrintReadyType = "printReady";
    public const string WindowReadyType = "windowReady";
    public const string ChunksRequestedType = "chunksRequested";
    public const string ChunksReleasedType = "chunksReleased";
    public const string AnchorMissingType = "anchorMissing";
    public const string ChunkFindCountType = "chunkFindCount";
    public const string SaveImageType = "saveImage";

    public sealed record Appearance(string Theme, string BodyFont, string CodeFont, double FontSize, string Accent)
    {
        public string Type => "appearance";
    }

    public sealed record Begin(int Generation, string BaseUrl, bool KeepPosition)
    {
        public string Type => "begin";

        /// <summary>True when the page keeps what it shows and swaps in only the sections that changed.</summary>
        public bool Patch { get; init; }
    }

    public sealed record Section(int Generation, string Html)
    {
        public string Type => "section";
    }

    public sealed record End(int Generation)
    {
        public string Type => "end";
    }

    public sealed record BeginWindowed(
        int Generation,
        string BaseUrl,
        bool KeepPosition,
        IReadOnlyList<int> ChunkChars,
        int BudgetChars,
        int? AnchorChunk,
        string? AnchorId)
    {
        public string Type => "beginWindowed";
    }

    public sealed record Chunk(int Generation, int Index, string Html)
    {
        public string Type => "chunk";
    }

    public sealed record ScrollToChunkHeading(int Generation, int Chunk, string Id)
    {
        public string Type => "scrollToChunkHeading";
    }

    public sealed record FindHighlight(int Generation, string Term, int? ActiveChunk, int? ActiveOrdinal)
    {
        public string Type => "findHighlight";
    }

    public sealed record FindClear(int Generation)
    {
        public string Type => "findClear";
    }

    public sealed record ScrollToId(string Id)
    {
        public string Type => "scrollToId";
    }

    public sealed record ScrollBetween(string? FromId, string? ToId, double Fraction)
    {
        public string Type => "scrollBetween";
    }

    public sealed record BottomInset(double Inset)
    {
        public string Type => "bottomInset";
    }

    public sealed record PreparePrint
    {
        public string Type => "preparePrint";
    }
}
