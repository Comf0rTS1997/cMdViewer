using System.IO;
using System.Text;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Infrastructure;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using cMdViewer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer;

/// <summary>Builds the service provider that wires the whole application together.</summary>
public static class AppComposition
{
    public const string ApplicationFolderName = AppIdentity.Name;

    private const string SettingsFileName = "settings.json";
    private const string AssetsFolderName = "Assets";
    private const string DocumentIconFileName = "MarkdownFile.ico";
    private const string WebViewDataFolderName = "WebView2";
    private const int FallbackCodePage = 1252;
    private const long MaxDocumentMegabytes = 128;
    private const long BytesPerMegabyte = 1024 * 1024;
    private const long MaxDocumentBytes = MaxDocumentMegabytes * BytesPerMegabyte;

    /// <summary>Per-user folder that holds settings, the crash log and the WebView2 profile.</summary>
    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ApplicationFolderName);

    public static IServiceProvider Build()
    {
        // Validating on build surfaces a missing registration at startup instead of at first use.
        return CreateServices().BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    /// <summary>All application registrations; tests replace the machine-bound ones before building.</summary>
    public static ServiceCollection CreateServices()
    {
        // The Windows-1252 fallback for non-UTF-8 files lives in the code pages provider, not in the default set.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var services = new ServiceCollection();
        AddDocumentServices(services);
        AddShellServices(services);
        AddViewModelsAndViews(services);
        return services;
    }

    private static void AddDocumentServices(IServiceCollection services)
    {
        services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(Path.Combine(DataDirectory, SettingsFileName)));
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IDocumentReader>(_ => new DocumentReader(Encoding.GetEncoding(FallbackCodePage), MaxDocumentBytes));
        services.AddSingleton<IMarkdownDocumentRenderer, MarkdownDocumentRenderer>();
        services.AddSingleton<IDocumentWriter, DocumentWriter>();

        // Each tab keeps its own back/forward history.
        services.AddScoped<DocumentHistory>();
    }

    private static void AddShellServices(IServiceCollection services)
    {
        // Each tab has its own WebView2; they all share one environment and profile folder, so they share one browser process.
        services.AddSingleton(_ => new MarkdownSurfaceEnvironment(Path.Combine(DataDirectory, WebViewDataFolderName)));
        services.AddScoped<MarkdownSurface>();
        services.AddScoped<IMarkdownSurface>(provider => provider.GetRequiredService<MarkdownSurface>());
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IFileAssociationService>(_ => CreateFileAssociationService());
        services.AddSingleton<FileAssociationSynchronizer>();
        services.AddSingleton<IFontCatalog, FontCatalog>();
        services.AddSingleton<IExternalLauncher, ExternalLauncher>();
        services.AddSingleton<IImageSaveService, ImageSaveService>();
        services.AddSingleton<IMarkdownEditorFactory, MarkdownEditorFactory>();
        services.AddSingleton<IUnsavedChangesPrompt, UnsavedChangesPrompt>();
        services.AddSingleton<IFileDialogService, FileDialogService>();
        services.AddSingleton<IMainPrintConfirmation, MainPrintConfirmation>();
        services.AddSingleton<IWindowService, WindowService>();
        services.AddSingleton<IAboutNoticeCatalog, AboutNoticeCatalog>();
        services.AddSingleton<IUiDispatcher, UiDispatcher>();
        services.AddSingleton<IFileProbe, FileProbe>();
    }

    private static void AddViewModelsAndViews(IServiceCollection services)
    {
        services.AddSingleton(MainWindowedLoadPolicy.Default);
        services.AddSingleton(MainEditPolicy.Default);
        services.AddSingleton<MainEditServices>();

        // Tab scope: one per tab, created by the tab factory.
        services.AddScoped<MainViewModel>();
        services.AddScoped<MainDocumentView>();

        // Window scope: one per window, created by the window factory and disposed when the window closes.
        services.AddScoped<MainWindowViewModel>();
        services.AddScoped<MainWindow>();

        services.AddSingleton<MainWindowManager>();
        services.AddSingleton<IMainTabFactory, MainTabFactory>();
        services.AddSingleton<IMainWindowFactory, MainWindowFactory>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<SettingsWindow>();
        services.AddTransient<AboutViewModel>();
        services.AddTransient<AboutWindow>();

        // Print scope: one per print window, with its own reading surface, created by the window service and disposed when the window closes.
        services.AddScoped<MainPrintViewModel>();
        services.AddScoped<MainPrintWindow>();
    }

    private static FileAssociationService CreateFileAssociationService()
    {
        var executablePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("The path of the running executable is unavailable.");
        var documentIconPath = Path.Combine(AppContext.BaseDirectory, AssetsFolderName, DocumentIconFileName);

        return new FileAssociationService(
            FileAssociationLocations.Production,
            executablePath,
            documentIconPath,
            InfrastructureNativeMethods.NotifyAssociationsChanged);
    }
}
