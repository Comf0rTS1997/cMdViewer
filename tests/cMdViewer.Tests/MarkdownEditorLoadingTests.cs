using System.Diagnostics;

namespace cMdViewer.Tests;

/// <summary>Proves the editor is loaded on demand, in a process of its own so that no other test has loaded it first and no test is left with a second copy of the app.</summary>
public sealed class MarkdownEditorLoadingTests
{
    private const string ProbeFolderName = "cMdViewer.LoadProbe";
    private const string ProbeFileName = "cMdViewer.LoadProbe.exe";
    private const string TargetFrameworkFolder = "net10.0-windows";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task TheEditorAndItsLibrary_AreNotLoadedByStartingTheApp_AndAreLoadedByTheFirstEditor()
    {
        var probe = ProbePath();
        Assert.True(File.Exists(probe), $"The probe was not built: {probe}");
        var start = new ProcessStartInfo(probe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(ProbeTimeout);
        await process.WaitForExitAsync(timeout.Token);

        Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}. {await output} {await errors}");
    }

    // The test and the probe are built into sibling folders for the same configuration.
    private static string ProbePath()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var configuration = output.Parent!.Name;
        var tests = output.Parent.Parent!.Parent!.Parent!;
        return Path.Combine(tests.FullName, ProbeFolderName, "bin", configuration, TargetFrameworkFolder, ProbeFileName);
    }
}
