using cMdViewer;
using cMdViewer.Core.Editing;
using cMdViewer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace cMdViewer.LoadProbe;

/// <summary>Starts the application's services and a tab, then creates one editor, and reports through its exit code when the editor's assemblies were loaded.</summary>
internal static class Program
{
    private const string EditorAssembly = "cMdViewer.Editor";
    private const string AvalonEditAssembly = "ICSharpCode.AvalonEdit";
    private const int LoadedTooEarly = 1;
    private const int NeverLoaded = 2;

    [STAThread]
    private static int Main()
    {
        using var provider = (ServiceProvider)AppComposition.Build();
        using var scope = provider.CreateScope();

        // A tab's view model is the most of the app that a tab builds without a window.
        _ = scope.ServiceProvider.GetRequiredService<MainViewModel>();
        var factory = provider.GetRequiredService<IMarkdownEditorFactory>();
        var before = Loaded();
        if (before.Contains(EditorAssembly) || before.Contains(AvalonEditAssembly))
        {
            Console.Error.WriteLine($"Loaded before any editor was created: {string.Join(", ", before)}");
            return LoadedTooEarly;
        }

        factory.Create().Dispose();
        var after = Loaded();
        if (!after.Contains(EditorAssembly) || !after.Contains(AvalonEditAssembly))
        {
            Console.Error.WriteLine($"Not loaded by creating an editor: {string.Join(", ", after)}");
            return NeverLoaded;
        }

        return 0;
    }

    private static HashSet<string?> Loaded() => [.. AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name)];
}
