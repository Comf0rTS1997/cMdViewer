using cMdViewer.Core.Rendering;
using static cMdViewer.Tests.MarkdownWindowedDocumentCorpus;

namespace cMdViewer.Tests;

/// <summary>The index pass publishes ids in chunk order and chunk requests wait for it, stop with it, and never see an id change.</summary>
public sealed class MarkdownWindowedIndexPassTests
{
    private const int SplitAtEveryHeading = 1;
    private const int ManyChunks = 6000;
    private const int TitleVariants = 40;
    private const int ConcurrentRounds = 6;
    private const int SettleMilliseconds = 60;
    private const int BatchesToReadBeforeStopping = 3;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly MarkdownDocumentRenderer renderer = new(SplitAtEveryHeading, int.MaxValue);

    [Fact]
    public void FirstChunk_RendersBeforeAnyPassRuns_AndMatchesTheFullRender()
    {
        var text = Documents["duplicate headings"];
        var full = Full(renderer, text);
        var document = renderer.OpenWindowed(text, CancellationToken.None);

        var first = document.RenderFirstChunk(CancellationToken.None);

        Assert.True(document.ChunkCount > 1);
        Assert.Equal(0, document.PublishedChunkCount);
        Assert.StartsWith(first.Html, full.Html, StringComparison.Ordinal);
        Assert.Equal(full.Headings.Take(first.Headings.Count), first.Headings);
    }

    [Fact]
    public async Task ChunksAfterTheFirst_WithoutAPass_FailInsteadOfWaitingForever()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await document.RenderChunkAsync(1, CancellationToken.None));
    }

    [Fact]
    public async Task ChunkRequestedBeforeThePassReachesIt_WaitsForItsIds()
    {
        var text = Documents["duplicate headings"];
        var full = Full(renderer, text);
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        await using var pass = document.StartIndexPass(CancellationToken.None);

        var last = await document.RenderChunkAsync(document.ChunkCount - 1, CancellationToken.None).AsTask().WaitAsync(Timeout);

        Assert.Equal(document.ChunkCount, document.PublishedChunkCount);
        Assert.Equal(full.Headings.TakeLast(last.Headings.Count), last.Headings);
    }

    [Fact]
    public async Task ChunkRequest_WithACancelledToken_Throws()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);
        await ReadIndexAsync(document);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await document.RenderChunkAsync(1, cts.Token));
    }

    [Fact]
    public async Task Batches_ArriveInChunkOrder_AndTheirIdsAreFindableAsSoonAsTheyArrive()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);
        var expectedChunk = 0;

        await using var pass = document.StartIndexPass(CancellationToken.None);
        await foreach (var batch in pass)
        {
            Assert.Equal(expectedChunk++, batch.ChunkIndex);
            Assert.True(document.PublishedChunkCount >= expectedChunk);
            foreach (var heading in batch.Headings)
            {
                Assert.True(document.TryFindChunk(heading.Id, out var chunk));
                Assert.Equal(batch.ChunkIndex, chunk);
            }
        }

        Assert.Equal(document.ChunkCount, expectedChunk);
    }

    [Fact]
    public async Task HeadingIds_AreUniqueAcrossTheWholeDocument_AndMapToTheirChunk()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);

        var batches = await ReadIndexAsync(document);

        var ids = batches.SelectMany(batch => batch.Headings).Select(heading => heading.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains(ids, id => id.EndsWith("-1", StringComparison.Ordinal));
        Assert.True(batches.Skip(1).Any(batch => batch.Headings.Count > 0), "The document did not span several chunks with headings.");
        Assert.False(document.TryFindChunk("no-such-heading", out _));
    }

    [Fact]
    public async Task IdsOfUnpublishedChunks_AreUnknownUntilTheirBatchIsPublished()
    {
        var document = renderer.OpenWindowed(string.Concat(Enumerable.Range(0, ManyChunks).Select(Chunk)), CancellationToken.None);

        Assert.False(document.TryFindChunk("heading-0", out _));
        await ReadIndexAsync(document);

        Assert.True(document.TryFindChunk("heading-0", out var first));
        Assert.Equal(0, first);
        Assert.True(document.TryFindChunk($"heading-{ManyChunks - 1}", out var last));
        Assert.Equal(ManyChunks - 1, last);
    }

    [Fact]
    public async Task DisposingThePassEarly_StopsItWithoutLosingWhatItPublished()
    {
        var text = string.Concat(Enumerable.Range(0, ManyChunks).Select(index => $"# Heading {index % TitleVariants}\n\ntext {index}\n\n"));
        var full = Full(renderer, text);
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        var received = new List<MarkdownWindowedIndexedChunk>();

        var pass = document.StartIndexPass(CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var batch in pass)
            {
                received.Add(batch);
                if (received.Count == BatchesToReadBeforeStopping)
                {
                    await pass.DisposeAsync();
                }
            }
        });

        var published = document.PublishedChunkCount;
        await Task.Delay(SettleMilliseconds);
        Assert.Equal(published, document.PublishedChunkCount);
        Assert.InRange(published, BatchesToReadBeforeStopping, document.ChunkCount - 1);
        for (var index = 0; index < published; index++)
        {
            var chunk = await document.RenderChunkAsync(index, CancellationToken.None);
            Assert.Equal(full.Headings.Skip(received.Take(index).Sum(batch => batch.Headings.Count)).Take(chunk.Headings.Count), chunk.Headings);
        }

        Assert.True(document.TryFindChunk(received[0].Headings[0].Id, out _));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await document.RenderChunkAsync(published, CancellationToken.None));
    }

    [Fact]
    public async Task PassCancelledThroughItsToken_ReportsTheCancellation_AndKeepsTheFirstChunkRenderable()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await using var pass = document.StartIndexPass(cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in pass)
            {
            }
        });

        Assert.Equal(0, document.PublishedChunkCount);
        Assert.NotEmpty(document.RenderFirstChunk(CancellationToken.None).Html);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await document.RenderChunkAsync(1, CancellationToken.None));
    }

    [Fact]
    public async Task PassCannotBeStartedOrReadTwice()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);

        await using var pass = document.StartIndexPass(CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() => document.StartIndexPass(CancellationToken.None));
        pass.GetAsyncEnumerator(CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => pass.GetAsyncEnumerator(CancellationToken.None));
    }

    [Fact]
    public void PassWithoutWorkers_Throws()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);

        Assert.Throws<ArgumentOutOfRangeException>(() => document.StartIndexPass(0, CancellationToken.None));
    }

    [Fact]
    public void Replay_HandsOutTheRecordedIdsInOrder_AndFailsLoudlyOnAMismatch()
    {
        var replay = new MarkdownWindowedHeadingReplay(3, ["a", "b"]);
        Assert.Equal("a", replay.Next("A"));
        Assert.Throws<InvalidOperationException>(replay.EnsureAllUsed);
        Assert.Equal("b", replay.Next("B"));
        replay.EnsureAllUsed();
        Assert.Throws<InvalidOperationException>(() => replay.Next("C"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(8)]
    public async Task AnyNumberOfWorkers_PublishTheSameIdsInTheSameOrder(int workers)
    {
        var text = Documents["duplicate headings"];
        var expected = Full(renderer, text).Headings;
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        var batches = new List<MarkdownWindowedIndexedChunk>();

        await using var pass = document.StartIndexPass(workers, CancellationToken.None);
        await foreach (var batch in pass)
        {
            batches.Add(batch);
        }

        Assert.Equal(expected, batches.SelectMany(batch => batch.Headings));
        Assert.Equal(Enumerable.Range(0, document.ChunkCount), batches.Select(batch => batch.ChunkIndex));
    }

    [Theory]
    [InlineData("duplicate headings")]
    [InlineData("footnotes")]
    [InlineData("definitions at the end")]
    [InlineData("mixed blocks")]
    public async Task ConcurrentChunkRequests_GiveTheSameResultsAsSequentialOnes(string name)
    {
        var text = Documents[name];
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        await ReadIndexAsync(document);
        var sequential = await RenderAsync(document, Enumerable.Range(0, document.ChunkCount));

        for (var round = 0; round < ConcurrentRounds; round++)
        {
            var concurrent = await Task.WhenAll(Enumerable.Range(0, document.ChunkCount).Reverse().Select(index => Task.Run(() => document.RenderChunkAsync(index, CancellationToken.None).AsTask())));

            var byIndex = concurrent.OrderBy(chunk => chunk.ChunkIndex).ToList();
            Assert.Equal(sequential.Select(chunk => chunk.Html), byIndex.Select(chunk => chunk.Html));
            Assert.Equal(sequential.SelectMany(chunk => chunk.Headings), byIndex.SelectMany(chunk => chunk.Headings));
        }
    }

    [Fact]
    public async Task ChunkRequests_WhileThePassRuns_WaitAndStillGiveTheFullRendersChunks()
    {
        var text = string.Concat(Enumerable.Range(0, ManyChunks).Select(Chunk));
        var full = Full(renderer, text);
        var document = renderer.OpenWindowed(text, CancellationToken.None);
        await using var pass = document.StartIndexPass(CancellationToken.None);

        var chunks = await Task.WhenAll(Enumerable.Range(0, document.ChunkCount).Reverse().Take(ManyChunks / 10).Select(index => Task.Run(() => document.RenderChunkAsync(index, CancellationToken.None).AsTask()))).WaitAsync(Timeout);

        var expectedByChunk = full.Headings.Select(heading => heading.Id).ToList();
        foreach (var chunk in chunks)
        {
            Assert.Equal(expectedByChunk[chunk.ChunkIndex], Assert.Single(chunk.Headings).Id);
        }
    }

    [Fact]
    public async Task Progress_ReportsEveryChunkOnce_InOrder_EndingAtTheTotal()
    {
        var document = renderer.OpenWindowed(Documents["duplicate headings"], CancellationToken.None);
        var progress = new RecordingProgress();

        await using var pass = document.StartIndexPass(progress, CancellationToken.None);
        await foreach (var _ in pass)
        {
        }

        var reports = progress.Reports;
        Assert.Equal(Enumerable.Range(1, document.ChunkCount), reports.Select(report => report.DoneChunks));
        Assert.All(reports, report => Assert.Equal(document.ChunkCount, report.TotalChunks));
        Assert.Equal(1.0, reports[^1].Fraction);
        Assert.True(reports.Zip(reports.Skip(1)).All(pair => pair.First.Fraction < pair.Second.Fraction));
    }

    [Fact]
    public async Task OpeningADocument_DoesNotStartIndexing_UntilAPassIsAskedFor()
    {
        var document = renderer.OpenWindowed(string.Concat(Enumerable.Range(0, ManyChunks).Select(Chunk)), CancellationToken.None);

        await Task.Delay(SettleMilliseconds);

        Assert.Equal(0, document.PublishedChunkCount);
        Assert.NotEmpty(document.RenderFirstChunk(CancellationToken.None).Html);
        Assert.Equal(0, document.PublishedChunkCount);
    }

    private sealed class RecordingProgress : IProgress<MarkdownWindowedProgress>
    {
        private readonly List<MarkdownWindowedProgress> reports = [];

        public IReadOnlyList<MarkdownWindowedProgress> Reports
        {
            get
            {
                lock (reports)
                {
                    return [.. reports];
                }
            }
        }

        public void Report(MarkdownWindowedProgress value)
        {
            lock (reports)
            {
                reports.Add(value);
            }
        }
    }

    private static string Chunk(int index) => $"# Heading {index}\n\ntext {index}\n\n";
}
