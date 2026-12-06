using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace cMdViewer.Infrastructure;

/// <summary>Keeps one viewer process per user session and forwards files opened later to it.</summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    private const int ConnectTimeoutMs = 3000;
    private const int BackoffFactor = 2;
    private const char PathSeparator = '\n';

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly string mutexName;
    private readonly string pipeName;
    private readonly CancellationTokenSource shutdown = new();
    private Mutex? primaryMutex;

    public SingleInstanceCoordinator(string instanceName)
    {
        mutexName = $@"Local\{instanceName}.Primary";
        pipeName = PipeNameFor(instanceName);
    }

    public event EventHandler<IReadOnlyList<string>>? OpenRequested;

    /// <summary>Raised on a worker thread each time the pipe server fails; it backs off and keeps serving.</summary>
    public event EventHandler<Exception>? ServerFailed;

    /// <summary>Pipe names are machine-wide while the mutex is per session, so each signed-in session gets its own pipe.</summary>
    public static string PipeNameFor(string instanceName)
    {
        using var process = Process.GetCurrentProcess();
        return $"{instanceName}.{Environment.UserName}.{process.SessionId}";
    }

    /// <summary>Takes the primary role for this session; forwarded paths only arrive once the caller starts serving.</summary>
    public bool TryBecomePrimary()
    {
        primaryMutex = new Mutex(true, mutexName, out var created);
        if (!created)
        {
            primaryMutex.Dispose();
            primaryMutex = null;
            return false;
        }

        return true;
    }

    /// <summary>Starts taking forwarded paths; a second instance that connects earlier waits for this, up to its connect timeout.</summary>
    public void StartServing()
    {
        if (primaryMutex is null)
        {
            throw new InvalidOperationException("Only the primary instance serves forwarded paths.");
        }

        _ = Task.Run(() => ServeAsync(shutdown.Token));
    }

    /// <summary>Sends the paths to the running instance; returns false when none answered.</summary>
    public bool TryForward(IReadOnlyList<string> paths)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(ConnectTimeoutMs);
            InfrastructureNativeMethods.AllowSetForegroundWindow(InfrastructureNativeMethods.AllowAnyProcess);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.Write(string.Join(PathSeparator, paths));
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        shutdown.Dispose();
        primaryMutex?.ReleaseMutex();
        primaryMutex?.Dispose();
    }

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        var retryDelay = FirstRetryDelay;
        try
        {
            while (true)
            {
                if (await TryServeOneAsync(cancellationToken))
                {
                    retryDelay = FirstRetryDelay;
                    continue;
                }

                await Task.Delay(retryDelay, cancellationToken);
                var nextDelay = retryDelay * BackoffFactor;
                retryDelay = nextDelay < MaxRetryDelay ? nextDelay : MaxRetryDelay;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down is the only way out of the loop.
            return;
        }
    }

    /// <summary>Serves one client; false when the pipe failed and the caller should back off before the next try.</summary>
    private async Task<bool> TryServeOneAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var server = new NamedPipeServerStream(
                pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await server.WaitForConnectionAsync(cancellationToken);
            using var reader = new StreamReader(server, Encoding.UTF8);
            var content = await reader.ReadToEndAsync(cancellationToken);
            OpenRequested?.Invoke(this, content.Split(PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A process squatting on the pipe name or a client dropping mid-message must neither stop the server nor make it spin.
            Trace.TraceWarning($"The single-instance pipe {pipeName} failed: {exception.Message}");
            ServerFailed?.Invoke(this, exception);
            return false;
        }
    }
}
