using System.Reflection;
using Microsoft.Win32;
using Xunit.Sdk;

[assembly: cMdViewer.Tests.RealRegistryGuard]

namespace cMdViewer.Tests;

/// <summary>Fails any test after which the user's real cMdViewer registration differs from how the test run found it.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class RealRegistryGuardAttribute : BeforeAfterTestAttribute
{
    private const string OpenCommandPath = @"shell\open\command";
    private const string Missing = "<missing>";

    private static readonly string[] GuardedKeys =
    [
        @"Software\Classes\cMdViewer.Markdown",
        @"Software\Classes\Applications\cMdViewer.exe",
        @"Software\cMdViewer",
    ];

    private static readonly Lazy<string> Baseline = new(Snapshot);

    private static int guardedTestCount;

    /// <summary>How many tests the guard has wrapped; proves it is active at assembly level.</summary>
    public static int GuardedTestCount => guardedTestCount;

    public override void Before(MethodInfo methodUnderTest)
    {
        _ = Baseline.Value;
        Interlocked.Increment(ref guardedTestCount);
    }

    public override void After(MethodInfo methodUnderTest)
    {
        var current = Snapshot();
        if (current == Baseline.Value)
        {
            return;
        }

        throw new InvalidOperationException(
            $"The real HKCU registration changed while {methodUnderTest.DeclaringType?.Name}.{methodUnderTest.Name} ran. Before: {Baseline.Value} After: {current}");
    }

    private static string Snapshot() => string.Join(" | ", GuardedKeys.Select(Describe));

    private static string Describe(string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key is null)
        {
            return $"{keyPath}={Missing}";
        }

        using var command = key.OpenSubKey(OpenCommandPath);
        return $"{keyPath}={command?.GetValue(null) as string ?? string.Empty}";
    }
}

public sealed class RealRegistryGuardTests
{
    [Fact]
    public void Guard_WrapsEveryTestInTheAssembly()
    {
        Assert.True(RealRegistryGuardAttribute.GuardedTestCount > 0, "The assembly-level registry guard did not run before this test.");
    }
}
