namespace cMdViewer.Core.Settings;

/// <summary>Applies setting changes immediately and writes them to disk after a short quiet period.</summary>
public sealed class SettingsService : ISettingsService, IDisposable
{
    private const int MaxBackgroundSaveAttempts = 3;

    private static readonly TimeSpan DefaultSaveDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(2);

    private readonly ISettingsStore store;
    private readonly TimeSpan saveDelay;
    private readonly TimeSpan retryDelay;
    private readonly Lock gate = new();
    private readonly Lock saveGate = new();
    private readonly Timer saveTimer;
    private AppSettings current;
    private bool isDirty;
    private bool isDisposed;
    private int failedBackgroundSaves;

    public SettingsService(ISettingsStore store)
        : this(store, DefaultSaveDelay, DefaultRetryDelay)
    {
    }

    /// <summary>Takes the quiet period and the first retry delay (doubled for each further retry) so tests need not wait seconds.</summary>
    internal SettingsService(ISettingsStore store, TimeSpan saveDelay, TimeSpan retryDelay)
    {
        this.store = store;
        this.saveDelay = saveDelay;
        this.retryDelay = retryDelay;
        current = store.Load();
        saveTimer = new Timer(_ => SaveInBackground(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public AppSettings Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    public void Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings previous;
        AppSettings updated;
        lock (gate)
        {
            previous = current;
            updated = change(current).Normalize();
            if (updated.Equals(previous))
            {
                return;
            }

            current = updated;
            isDirty = true;
            failedBackgroundSaves = 0;
        }

        saveTimer.Change(saveDelay, Timeout.InfiniteTimeSpan);
        Changed?.Invoke(this, new SettingsChangedEventArgs(previous, updated));
    }

    public void Flush()
    {
        // The save timer and an explicit flush (exit, dispose) may run together; two saves must never write the file at once.
        lock (saveGate)
        {
            AppSettings snapshot;
            lock (gate)
            {
                if (!isDirty)
                {
                    return;
                }

                snapshot = current;
                isDirty = false;
            }

            try
            {
                store.Save(snapshot);
            }
            catch
            {
                // The snapshot never reached the disk, so it still has to be saved.
                lock (gate)
                {
                    isDirty = true;
                }

                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            isDisposed = true;
        }

        saveTimer.Dispose();
        Flush();
    }

    /// <summary>Nobody on the timer thread can report a failed write, so a disk or permission error keeps the settings dirty and retries; an explicit flush still throws.</summary>
    private void SaveInBackground()
    {
        try
        {
            Flush();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ScheduleRetry();
        }
    }

    private void ScheduleRetry()
    {
        lock (gate)
        {
            failedBackgroundSaves++;
            if (isDisposed || failedBackgroundSaves >= MaxBackgroundSaveAttempts)
            {
                return;
            }

            saveTimer.Change(retryDelay * (1 << (failedBackgroundSaves - 1)), Timeout.InfiniteTimeSpan);
        }
    }
}
