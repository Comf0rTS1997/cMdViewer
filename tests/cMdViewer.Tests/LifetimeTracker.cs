using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.Tests;

/// <summary>Holds only weak references to what a test released, and proves the garbage collector reclaims every one of them.</summary>
internal sealed class LifetimeTracker
{
    private static readonly TimeSpan CollectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);

    private readonly List<TrackedObject> tracked = [];

    public int Count => tracked.Count;

    public IReadOnlyList<string> Alive => [.. tracked.Where(entry => entry.Reference.IsAlive).Select(entry => entry.Name)];

    public void Track(object target)
    {
        var kind = target.GetType().Name;
        var number = tracked.Count(entry => entry.Kind == kind) + 1;
        tracked.Add(new TrackedObject(kind, $"{kind} #{number}", new WeakReference(target)));
    }

    /// <summary>Lets the dispatcher run what closing queued, then collects until nothing tracked survives or the timeout passes.</summary>
    public async Task AssertCollectedAsync()
    {
        var deadline = DateTime.UtcNow + CollectTimeout;
        while (true)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            LifetimeLayoutScratch.Clear();
            CollectEverything();
            var alive = Alive;
            if (alive.Count == 0)
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Still reachable after closing: {string.Join(", ", alive)}");
            await Task.Delay(RetryInterval);
        }
    }

    private static void CollectEverything()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed record TrackedObject(string Kind, string Name, WeakReference Reference);
}

/// <summary>Records each reading surface the tab scopes create, weakly, so a test can pick up the ones behind its tabs.</summary>
internal sealed class LifetimeSurfaces
{
    private readonly List<WeakReference<MarkdownSurface>> created = [];

    /// <summary>Every surface still alive, oldest first.</summary>
    public IReadOnlyList<MarkdownSurface> Alive
    {
        get
        {
            var alive = new List<MarkdownSurface>();
            foreach (var reference in created)
            {
                if (reference.TryGetTarget(out var surface))
                {
                    alive.Add(surface);
                }
            }

            return alive;
        }
    }

    public MarkdownSurface Record(MarkdownSurface surface)
    {
        created.Add(new WeakReference<MarkdownSurface>(surface));
        return surface;
    }
}

/// <summary>Reads like the app's reader and tracks each document it returns, so a test can prove a finished load lets go of the text.</summary>
internal sealed class LifetimeDocumentReader(LifetimeTracker sources) : IDocumentReader
{
    private const int FallbackCodePage = 1252;
    private const long MaxDocumentBytes = 128L * 1024 * 1024;

    // Taken from the provider itself, because the reader may be built before the composition registers it.
    private readonly DocumentReader reader = new(CodePagesEncodingProvider.Instance.GetEncoding(FallbackCodePage)!, MaxDocumentBytes);

    public async Task<DocumentSource> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var source = await reader.ReadAsync(path, cancellationToken);
        sources.Track(source);
        sources.Track(source.Text);
        return source;
    }
}

/// <summary>The real composition with settings, registry and the WebView2 profile moved under a test folder, and main windows built unshown.</summary>
internal static class LifetimeComposition
{
    private const string SandboxParent = @"Software\cMdViewerTests";
    private const string ExecutablePath = @"C:\Tools\cMdViewer\cMdViewer.exe";
    private const string IconPath = @"C:\Tools\cMdViewer\Assets\MarkdownFile.ico";
    private const string SettingsFileName = "settings.json";
    private const string WebViewFolderName = "WebView2";

    public static ServiceProvider Build(string folder, LifetimeSurfaces surfaces, IDocumentReader reader) =>
        Build(folder, surfaces, reader, _ => { });

    /// <summary>Like the plain build, with the caller's last word on the registrations, such as a lowered windowed-load policy.</summary>
    public static ServiceProvider Build(string folder, LifetimeSurfaces surfaces, IDocumentReader reader, Action<IServiceCollection> configure)
    {
        var services = AppComposition.CreateServices();
        var sandboxRoot = $@"{SandboxParent}\{Guid.NewGuid():N}";
        var locations = new FileAssociationLocations($@"{sandboxRoot}\Classes", $@"{sandboxRoot}\Capabilities", $@"{sandboxRoot}\RegisteredApplications");

        // Later registrations win: machine-bound services move into throw-away locations and every surface is recorded.
        services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(Path.Combine(folder, SettingsFileName)));
        services.AddSingleton<IFileAssociationService>(_ => new FileAssociationService(locations, ExecutablePath, IconPath, () => { }));
        services.AddSingleton(_ => new MarkdownSurfaceEnvironment(Path.Combine(folder, WebViewFolderName)));
        services.AddSingleton(reader);
        services.AddScoped(provider => surfaces.Record(ActivatorUtilities.CreateInstance<MarkdownSurface>(provider)));
        services.AddSingleton<IMainWindowFactory, UnshownMainWindowFactory>();
        configure(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>Mirrors App startup except the file association sync, which would write to the registry, and the shown windows.</summary>
    public static void StartLikeTheApp(IServiceProvider provider)
    {
        provider.GetRequiredService<ISettingsService>();
        provider.GetRequiredService<IThemeService>().Start();
    }
}

/// <summary>Hosts a window's tab views the way the main window's tab host does, in a native window that is never shown, so each WebView2 really starts.</summary>
internal sealed class LifetimeTabHost : IDisposable
{
    private const string HostWindowName = "cMdViewer lifetime test";
    private const int HostWidth = 1024;
    private const int HostHeight = 768;
    private const int OffScreenPosition = -32000;

    // Popup without WS_VISIBLE, kept off the taskbar and never activated.
    private const int PopupStyle = unchecked((int)0x80000000);
    private const int ToolWindowExtendedStyle = 0x00000080;
    private const int NoActivateExtendedStyle = 0x08000000;

    // Mirrors the main window's TabHost: every view stays in the tree and only the selected one is visible.
    private const string TabHostXaml = """
        <ItemsControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                      Focusable="False"
                      ItemsSource="{Binding Tabs}">
            <ItemsControl.Resources>
                <BooleanToVisibilityConverter x:Key="BooleanToVisibility" />
            </ItemsControl.Resources>
            <ItemsControl.ItemsPanel>
                <ItemsPanelTemplate>
                    <Grid />
                </ItemsPanelTemplate>
            </ItemsControl.ItemsPanel>
            <ItemsControl.ItemTemplate>
                <DataTemplate>
                    <ContentControl Content="{Binding View}"
                                    Focusable="False"
                                    IsTabStop="False"
                                    Visibility="{Binding IsSelected, Converter={StaticResource BooleanToVisibility}}" />
                </DataTemplate>
            </ItemsControl.ItemTemplate>
        </ItemsControl>
        """;

    private readonly HwndSource window;

    public LifetimeTabHost(MainWindowViewModel viewModel)
    {
        var host = (ItemsControl)XamlReader.Parse(TabHostXaml);
        host.DataContext = viewModel;
        window = new HwndSource(new HwndSourceParameters(HostWindowName)
        {
            Width = HostWidth,
            Height = HostHeight,
            PositionX = OffScreenPosition,
            PositionY = OffScreenPosition,
            WindowStyle = PopupStyle,
            ExtendedWindowStyle = ToolWindowExtendedStyle | NoActivateExtendedStyle,
        })
        {
            RootVisual = host,
        };
    }

    public void Dispose()
    {
        window.RootVisual = null;
        window.Dispose();
    }
}
