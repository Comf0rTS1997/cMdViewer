using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.Services;

/// <summary>Builds each tab in its own scope, so closing the tab releases its reading surface, history, view model and view together.</summary>
public sealed class MainTabFactory : IMainTabFactory
{
    private readonly IServiceScopeFactory scopes;

    public MainTabFactory(IServiceScopeFactory scopes)
    {
        this.scopes = scopes;
    }

    public MainTab Create()
    {
        var scope = scopes.CreateScope();
        try
        {
            var services = scope.ServiceProvider;
            var viewModel = services.GetRequiredService<MainViewModel>();
            viewModel.Initialize();
            var view = services.GetRequiredService<MainDocumentView>();
            AppStartupTrace.MarkTab(AppStartupTrace.TabCreated, services.GetRequiredService<IMarkdownSurface>());
            return new MainTab(viewModel, view, scope);
        }
        catch
        {
            // Whatever the half-built tab already created is released before the failure goes on.
            scope.Dispose();
            throw;
        }
    }
}
