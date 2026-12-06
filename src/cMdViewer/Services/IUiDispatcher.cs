namespace cMdViewer.Services;

/// <summary>Marshals work onto the UI thread without tying the view models to WPF's dispatcher.</summary>
public interface IUiDispatcher
{
    /// <summary>Runs the action inline on the UI thread, or queues it there when called from another thread.</summary>
    void Run(Action action);

    /// <summary>Completes once the UI callback that is running now has returned to the message loop.</summary>
    Task YieldAsync();
}
