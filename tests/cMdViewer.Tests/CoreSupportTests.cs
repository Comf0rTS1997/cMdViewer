using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;

namespace cMdViewer.Tests;

public sealed class CoreSupportTests
{
    private const int BackgroundSaveAttempts = 3;
    private const int RetryQuietFactor = 10;

    private static readonly TimeSpan SaveWaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TestSaveDelay = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan TestRetryDelay = TimeSpan.FromMilliseconds(20);

    [Fact]
    public void History_NavigatesBackAndForward_AndDropsForwardEntriesOnNewVisit()
    {
        var history = new DocumentHistory();
        history.Visit("a.md");
        history.Visit("b.md");
        history.Visit("c.md");

        Assert.Equal("b.md", history.GoBack());
        Assert.Equal("a.md", history.GoBack());
        Assert.False(history.CanGoBack);
        Assert.Equal("b.md", history.GoForward());

        history.Visit("d.md");

        Assert.False(history.CanGoForward);
        Assert.Equal("b.md", history.GoBack());
    }

    [Fact]
    public void History_TargetsPeekWithoutMoving_AndMatchWhereGoBackAndGoForwardLand()
    {
        var history = new DocumentHistory();
        Assert.Null(history.BackTarget);
        Assert.Null(history.ForwardTarget);
        history.Visit("a.md");
        history.Visit("b.md");

        Assert.Equal("a.md", history.BackTarget);
        Assert.Equal("b.md", history.Current);
        Assert.Null(history.ForwardTarget);
        Assert.Equal(history.BackTarget, history.GoBack());
        Assert.Equal("b.md", history.ForwardTarget);
        Assert.Equal("a.md", history.Current);
        Assert.Equal(history.ForwardTarget, history.GoForward());
        Assert.Equal("b.md", history.Current);
    }

    [Fact]
    public void History_IgnoresRepeatedVisitOfCurrentDocument()
    {
        var history = new DocumentHistory();
        history.Visit("a.md");
        history.Visit("A.MD");

        Assert.False(history.CanGoBack);
    }

    [Theory]
    [InlineData(100, 110, 90)]
    [InlineData(30, 50, 30)]
    [InlineData(500, 500, 400)]
    [InlineData(105, 110, 100)]
    public void ZoomLevels_StepFromAnyValue(int current, int next, int previous)
    {
        Assert.Equal(next, ZoomLevels.Next(current));
        Assert.Equal(previous, ZoomLevels.Previous(current));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    public void FileSizeFormatter_UsesBinaryUnits(long bytes, string expected)
    {
        Assert.Equal(expected, FileSizeFormatter.Format(bytes));
    }

    [Fact]
    public void VirtualHost_MapsDriveDocumentsToDriveHost_WithEscapedPath()
    {
        var host = DocumentVirtualHost.For(@"C:\Users\Jane Doe\docs\readme.md");

        Assert.Equal("drive-c.local", host.HostName);
        Assert.Equal(@"C:\", host.RootFolder);
        Assert.Equal("https://drive-c.local/Users/Jane%20Doe/docs/", host.BaseUrl);
    }

    // The share root is mapped, not the document's folder, so links that climb above the folder still resolve (the old mapping cut them off).
    [Fact]
    public void VirtualHost_MapsUncDocumentsAtTheShareRoot_WithTheFolderInTheBaseUrl()
    {
        var host = DocumentVirtualHost.For(@"\\server\share\my notes\readme.md");

        Assert.Equal("doc-unc.local", host.HostName);
        Assert.Equal(@"\\server\share", host.RootFolder);
        Assert.Equal("https://doc-unc.local/my%20notes/", host.BaseUrl);
    }

    [Theory]
    [InlineData(@"\\server\share\notes\deep\readme.md", "../img/x.png", "https://doc-unc.local/notes/img/x.png", @"\\server\share\notes\img\x.png")]
    [InlineData(@"\\server\share\notes\readme.md", "../img/x.png", "https://doc-unc.local/img/x.png", @"\\server\share\img\x.png")]
    [InlineData(@"\\server\share\readme.md", "img/x.png", "https://doc-unc.local/img/x.png", @"\\server\share\img\x.png")]
    [InlineData(@"C:\docs\guide\readme.md", "../img/x.png", "https://drive-c.local/docs/img/x.png", @"C:\docs\img\x.png")]
    public void VirtualHost_ResolvesRelativeLinksToTheFileBesideTheDocument(string documentPath, string link, string expectedUrl, string expectedFile)
    {
        var host = DocumentVirtualHost.For(documentPath);

        var url = new Uri(new Uri(host.BaseUrl), link);

        Assert.Equal(expectedUrl, url.AbsoluteUri);
        Assert.Equal(host.HostName, url.Host);

        // WebView2 serves a virtual host URL from the mapped folder plus the URL path.
        var file = Path.Combine(host.RootFolder, Uri.UnescapeDataString(url.AbsolutePath.TrimStart('/')).Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(expectedFile, file);
    }

    [Fact]
    public void RecentFiles_AreDeduplicatedCaseInsensitively_AndCapped()
    {
        var settings = new AppSettings();
        foreach (var i in Enumerable.Range(0, 30))
        {
            settings = settings.WithRecentFile($@"C:\f{i}.md");
        }

        settings = settings.WithRecentFile(@"C:\F29.md");

        Assert.Equal(AppSettings.MaxRecentFiles, settings.RecentFiles.Count);
        Assert.Equal(@"C:\F29.md", settings.RecentFiles[0]);
        Assert.Single(settings.RecentFiles, path => path.Equals(@"C:\f29.md", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AppSettings_OpenInANewWindowByDefault_AndCompareTheOpenMode()
    {
        var defaults = new AppSettings();

        Assert.Equal(OpenMode.NewWindow, defaults.OpenMode);
        Assert.Equal(defaults, defaults with { OpenMode = OpenMode.NewWindow });
        Assert.NotEqual(defaults, defaults with { OpenMode = OpenMode.NewTab });
    }

    [Fact]
    public void SettingsService_RaisesChangedOnlyForRealChanges_AndPersistsOnFlush()
    {
        var store = new InMemoryStore();
        using var service = new SettingsService(store);
        var raised = 0;
        service.Changed += (_, _) => raised++;

        service.Update(s => s with { Theme = ThemeMode.Dark });
        service.Update(s => s with { Theme = ThemeMode.Dark });
        service.Flush();

        Assert.Equal(1, raised);
        Assert.Equal(ThemeMode.Dark, store.Saved?.Theme);
    }

    [Fact]
    public void SettingsService_SerializesConcurrentFlushes()
    {
        using var store = new BlockingFirstSaveStore();
        using var service = new SettingsService(store);
        service.Update(s => s with { Theme = ThemeMode.Dark });
        var timerFlush = new Thread(service.Flush);
        timerFlush.Start();
        Assert.True(store.FirstSaveEntered.Wait(SaveWaitTimeout), "The first save never started.");

        service.Update(s => s with { Theme = ThemeMode.Light });
        var exitFlush = new Thread(service.Flush);
        exitFlush.Start();
        WaitUntilBlockedOrFinished(exitFlush);
        store.ReleaseFirstSave.Set();

        Assert.True(timerFlush.Join(SaveWaitTimeout) && exitFlush.Join(SaveWaitTimeout), "A flush never finished.");
        Assert.Equal(1, store.MaxConcurrentSaves);
        Assert.Equal(ThemeMode.Light, store.Saved?.Theme);
    }

    [Fact]
    public void SettingsService_RetriesABackgroundSaveThatFailsOnTheDisk_UntilItSucceeds()
    {
        var store = new FailingStore(2);
        using var service = new SettingsService(store, TestSaveDelay, TestRetryDelay);

        service.Update(s => s with { Theme = ThemeMode.Dark });

        Assert.True(store.Saved.Wait(SaveWaitTimeout), "The settings were never saved.");
        Assert.Equal(3, store.Attempts);
        Assert.Equal(ThemeMode.Dark, store.LastSaved?.Theme);
    }

    [Fact]
    public void SettingsService_StopsRetryingInTheBackground_ButAnExplicitFlushStillReportsTheFailure()
    {
        var store = new FailingStore(int.MaxValue);
        using var service = new SettingsService(store, TestSaveDelay, TestRetryDelay);
        service.Update(s => s with { Theme = ThemeMode.Dark });

        var deadline = DateTime.UtcNow + SaveWaitTimeout;
        while (store.Attempts < BackgroundSaveAttempts)
        {
            Assert.True(DateTime.UtcNow < deadline, "The background save was not retried.");
            Thread.Sleep(TestRetryDelay);
        }

        Thread.Sleep(TestRetryDelay * RetryQuietFactor);
        Assert.Equal(BackgroundSaveAttempts, store.Attempts);
        Assert.Throws<IOException>(service.Flush);

        // The failed save left the settings dirty, so they are written once the disk recovers.
        store.FailuresLeft = 0;
        service.Flush();
        Assert.Equal(ThemeMode.Dark, store.LastSaved?.Theme);
    }

    [Fact]
    public void DocumentWatcher_RaisesChanged_WhenTheWatcherReportsAnError()
    {
        var folder = Directory.CreateTempSubdirectory("cMdViewerWatcher").FullName;
        try
        {
            var path = Path.Combine(folder, "doc.md");
            File.WriteAllText(path, "# Doc");
            using var watcher = new DocumentWatcher(path);
            using var changed = new ManualResetEventSlim();
            watcher.Changed += (_, _) => changed.Set();

            watcher.OnWatcherError(watcher, new ErrorEventArgs(new InternalBufferOverflowException()));

            Assert.True(changed.Wait(SaveWaitTimeout), "A watcher error did not trigger a reload.");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void WaitUntilBlockedOrFinished(Thread thread)
    {
        var deadline = DateTime.UtcNow + SaveWaitTimeout;
        while (thread.IsAlive && (thread.ThreadState & ThreadState.WaitSleepJoin) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The second flush neither blocked nor finished.");
            Thread.Yield();
        }
    }

    /// <summary>Holds the first save open so a second flush has to overlap it, and counts overlapping saves.</summary>
    private sealed class BlockingFirstSaveStore : ISettingsStore, IDisposable
    {
        private int activeSaves;
        private int saveCount;

        public ManualResetEventSlim FirstSaveEntered { get; } = new();

        public ManualResetEventSlim ReleaseFirstSave { get; } = new();

        public int MaxConcurrentSaves { get; private set; }

        public AppSettings? Saved { get; private set; }

        public AppSettings Load() => new();

        public void Save(AppSettings settings)
        {
            var active = Interlocked.Increment(ref activeSaves);
            MaxConcurrentSaves = Math.Max(MaxConcurrentSaves, active);
            if (Interlocked.Increment(ref saveCount) == 1)
            {
                FirstSaveEntered.Set();
                ReleaseFirstSave.Wait(SaveWaitTimeout);
            }

            Saved = settings;
            Interlocked.Decrement(ref activeSaves);
        }

        public void Dispose()
        {
            FirstSaveEntered.Dispose();
            ReleaseFirstSave.Dispose();
        }
    }

    /// <summary>Throws an IOException for the given number of saves, then saves normally.</summary>
    private sealed class FailingStore(int failures) : ISettingsStore
    {
        private int attempts;

        public int FailuresLeft { get; set; } = failures;

        public int Attempts => Volatile.Read(ref attempts);

        public ManualResetEventSlim Saved { get; } = new();

        public AppSettings? LastSaved { get; private set; }

        public AppSettings Load() => new();

        public void Save(AppSettings settings)
        {
            Interlocked.Increment(ref attempts);
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new IOException("The disk is busy.");
            }

            LastSaved = settings;
            Saved.Set();
        }
    }

    private sealed class InMemoryStore : ISettingsStore
    {
        public AppSettings? Saved { get; private set; }

        public AppSettings Load() => new();

        public void Save(AppSettings settings) => Saved = settings;
    }
}
