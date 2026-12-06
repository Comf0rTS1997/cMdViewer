namespace cMdViewer.Core.Documents;

/// <summary>Raises <see cref="Changed"/> once after a burst of file system events settles.</summary>
public sealed class DocumentWatcher : IDisposable
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(350);

    private readonly FileSystemWatcher watcher;
    private readonly Timer debounceTimer;

    public DocumentWatcher(string path)
    {
        var fullPath = Path.GetFullPath(path);
        debounceTimer = new Timer(_ => Changed?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, Timeout.Infinite);
        watcher = new FileSystemWatcher(Path.GetDirectoryName(fullPath)!, Path.GetFileName(fullPath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };

        watcher.Changed += OnFileEvent;
        watcher.Created += OnFileEvent;
        watcher.Renamed += OnFileEvent;
        watcher.Error += OnWatcherError;
        watcher.EnableRaisingEvents = true;
    }

    public event EventHandler? Changed;

    public void Dispose()
    {
        watcher.Dispose();
        debounceTimer.Dispose();
    }

    /// <summary>An overflowed or broken watcher may have missed a change, so the document is reloaded to be safe.</summary>
    internal void OnWatcherError(object? sender, ErrorEventArgs e)
    {
        debounceTimer.Change(DebounceDelay, Timeout.InfiniteTimeSpan);
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        debounceTimer.Change(DebounceDelay, Timeout.InfiniteTimeSpan);
    }
}
