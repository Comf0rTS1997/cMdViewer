using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace cMdViewer.Tests;

/// <summary>Owns the single WPF application a process may have, with the app's resources, on a dedicated STA thread that pumps messages.</summary>
public sealed class WpfAppFixture : IDisposable
{
    private const string ThreadName = "WPF test dispatcher";

    // Mirrors the dictionaries App.xaml merges.
    private const string LayoutDictionaryUri = "pack://application:,,,/cMdViewer;component/Resources/Layout.xaml";

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);

    private readonly Thread thread;
    private readonly TaskCompletionSource<Dispatcher> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock gate = new();
    private readonly List<Exception> unhandledExceptions = [];

    public WpfAppFixture()
    {
        thread = new Thread(RunDispatcher) { IsBackground = true, Name = ThreadName };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Dispatcher = started.Task.GetAwaiter().GetResult();
    }

    public Dispatcher Dispatcher { get; }

    public Task RunAsync(Func<Task> action) => Dispatcher.InvokeAsync(action).Task.Unwrap();

    public Task<T> RunAsync<T>(Func<T> action) => Dispatcher.InvokeAsync(action).Task;

    /// <summary>Returns and clears the exceptions that escaped to the dispatcher since the last call.</summary>
    public IReadOnlyList<Exception> TakeUnhandledExceptions()
    {
        lock (gate)
        {
            var taken = unhandledExceptions.ToArray();
            unhandledExceptions.Clear();
            return taken;
        }
    }

    public void Dispose()
    {
        Dispatcher.InvokeShutdown();
        thread.Join(ShutdownTimeout);
    }

    private void RunDispatcher()
    {
        try
        {
            // Not the real App: Application's constructor queues OnStartup for the first dispatcher pump, which would start the whole app.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
            app.Resources.MergedDictionaries.Add(new ControlsDictionary());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(LayoutDictionaryUri, UriKind.Absolute) });
            app.DispatcherUnhandledException += OnDispatcherUnhandledException;
            started.SetResult(Dispatcher.CurrentDispatcher);
        }
        catch (Exception exception)
        {
            // Handed to the constructor, which rethrows it on the test thread.
            started.SetException(exception);
            return;
        }

        Dispatcher.Run();
    }

    // Recorded rather than left to crash the test host; every test asserts the list stays empty.
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        lock (gate)
        {
            unhandledExceptions.Add(e.Exception);
        }

        e.Handled = true;
    }
}

/// <summary>Tests that need the WPF application share one dispatcher thread and never run in parallel.</summary>
[CollectionDefinition(Name)]
public sealed class WpfCollection : ICollectionFixture<WpfAppFixture>
{
    public const string Name = "WPF application";
}
