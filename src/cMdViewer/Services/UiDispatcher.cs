using System.Windows.Threading;

namespace cMdViewer.Services;

/// <summary>The WPF dispatcher of the thread that created this instance, which is the UI thread in the app.</summary>
public sealed class UiDispatcher : IUiDispatcher
{
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

    public void Run(Action action)
    {
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    // Background priority lets input and rendering queued by the callback run first.
    public Task YieldAsync() => dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Background).Task;
}
