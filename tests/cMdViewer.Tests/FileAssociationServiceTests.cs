using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using Microsoft.Win32;

namespace cMdViewer.Tests;

/// <summary>Runs the real registry code against a throw-away HKCU key, never against Software\Classes.</summary>
public sealed class FileAssociationServiceTests : IDisposable
{
    private const string SandboxParent = @"Software\cMdViewerTests";
    private const string ExecutablePath = @"C:\Tools\cMdViewer\cMdViewer.exe";
    private const string MovedExecutablePath = @"D:\Apps\cMdViewer\cMdViewer.exe";
    private const string TestHostExecutablePath = @"C:\Develop\cMdViewer\tests\bin\testhost.exe";
    private const string RenamedExecutablePath = @"C:\Tools\cMdViewer\MarkdownViewer.exe";
    private const string IconPath = @"C:\Tools\cMdViewer\Assets\MarkdownFile.ico";
    private const string OpenCommandPath = @"shell\open\command";
    private const string ApplicationName = "cMdViewer";
    private const string ApplicationKey = @"Applications\cMdViewer.exe";
    private const string ForeignProgId = "OtherEditor.Markdown";
    private const string ForeignDefault = "OtherEditor.Document";
    private const string PreExistingExtension = ".md";
    private const string RetiredExtension = ".mdx-retired";

    private readonly string sandboxRoot = $@"{SandboxParent}\{Guid.NewGuid():N}";
    private readonly FileAssociationLocations locations;
    private int shellNotifications;

    public FileAssociationServiceTests()
    {
        locations = new FileAssociationLocations(
            $@"{sandboxRoot}\Classes",
            $@"{sandboxRoot}\Capabilities",
            $@"{sandboxRoot}\RegisteredApplications");
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(sandboxRoot, false);
        using var parent = Registry.CurrentUser.OpenSubKey(SandboxParent);
        if (parent is null || parent.SubKeyCount > 0 || parent.ValueCount > 0)
        {
            return;
        }

        parent.Close();
        Registry.CurrentUser.DeleteSubKey(SandboxParent, false);
    }

    [Fact]
    public void IsRegistered_IsFalse_BeforeRegister()
    {
        Assert.False(CreateService(ExecutablePath).IsRegistered);
    }

    [Fact]
    public void Register_WritesProgIdOpenWithApplicationAndCapabilities()
    {
        var service = CreateService(ExecutablePath);

        service.Register();

        var progId = $@"{locations.ClassesKey}\{FileAssociationService.ProgId}";
        Assert.Equal(OpenCommand(ExecutablePath), ReadDefault($@"{progId}\{OpenCommandPath}"));
        Assert.Equal($"\"{IconPath}\"", ReadDefault($@"{progId}\DefaultIcon"));
        Assert.Equal(OpenCommand(ExecutablePath), ReadDefault($@"{locations.ClassesKey}\{ApplicationKey}\{OpenCommandPath}"));
        Assert.Equal(DocumentFileTypes.MarkdownExtensions.Order(), ValueNames($@"{locations.ClassesKey}\{ApplicationKey}\SupportedTypes").Order());

        var capabilities = $@"{locations.CapabilitiesRootKey}\Capabilities";
        Assert.Equal(ApplicationName, ReadValue(capabilities, "ApplicationName"));
        Assert.Equal(capabilities, ReadValue(locations.RegisteredApplicationsKey, ApplicationName));
        foreach (var extension in DocumentFileTypes.MarkdownExtensions)
        {
            Assert.Contains(FileAssociationService.ProgId, ValueNames($@"{locations.ClassesKey}\{extension}\OpenWithProgids"));
            Assert.Equal(FileAssociationService.ProgId, ReadValue($@"{capabilities}\FileAssociations", extension));
        }

        Assert.True(service.IsRegistered);
        Assert.Equal(1, shellNotifications);
    }

    [Fact]
    public void Register_IsIdempotent()
    {
        var service = CreateService(ExecutablePath);

        service.Register();
        service.Register();

        Assert.True(service.IsRegistered);
        Assert.Single(ValueNames($@"{locations.ClassesKey}\{PreExistingExtension}\OpenWithProgids"));
        Assert.Single(ValueNames(locations.RegisteredApplicationsKey));
        Assert.Equal(2, shellNotifications);
    }

    [Fact]
    public void MovedExecutable_IsNotRegistered_UntilRegisteredAgain()
    {
        var original = CreateService(ExecutablePath);
        original.Register();
        var moved = CreateService(MovedExecutablePath);

        Assert.False(moved.IsRegistered);

        moved.Register();

        Assert.True(moved.IsRegistered);
        Assert.False(original.IsRegistered);
        Assert.Equal(OpenCommand(MovedExecutablePath), ReadDefault($@"{locations.ClassesKey}\{ApplicationKey}\{OpenCommandPath}"));
    }

    [Fact]
    public void Synchronizer_RepairsARegistrationLeftByAMovedExecutable()
    {
        CreateService(ExecutablePath).Register();
        using var settings = new SettingsService(new InMemorySettingsStore(new AppSettings()));
        var moved = CreateService(MovedExecutablePath);
        var synchronizer = new FileAssociationSynchronizer(settings, moved);

        synchronizer.Start();

        Assert.True(synchronizer.IsRegistered);
        Assert.Null(synchronizer.LastError);
        Assert.Equal(OpenCommand(MovedExecutablePath), ReadDefault($@"{locations.ClassesKey}\{FileAssociationService.ProgId}\{OpenCommandPath}"));
    }

    [Fact]
    public void Synchronizer_UnregistersWhenTheSettingIsTurnedOff()
    {
        using var settings = new SettingsService(new InMemorySettingsStore(new AppSettings()));
        var service = CreateService(ExecutablePath);
        var synchronizer = new FileAssociationSynchronizer(settings, service);
        synchronizer.Start();

        settings.Update(s => s with { RegisterFileAssociations = false });

        Assert.False(service.IsRegistered);
        Assert.False(KeyExists($@"{locations.ClassesKey}\{FileAssociationService.ProgId}"));
    }

    [Fact]
    public void Synchronizer_TurnedOff_RemovesARegistrationThatPointsAtAnotherCopy()
    {
        CreateService(ExecutablePath).Register();
        using var settings = new SettingsService(new InMemorySettingsStore(new AppSettings { RegisterFileAssociations = false }));
        var moved = CreateService(MovedExecutablePath);
        var synchronizer = new FileAssociationSynchronizer(settings, moved);
        Assert.True(moved.HasRegistration);
        Assert.False(moved.IsRegistered);

        synchronizer.Start();

        Assert.Null(synchronizer.LastError);
        Assert.False(moved.HasRegistration);
        Assert.False(KeyExists($@"{locations.ClassesKey}\{FileAssociationService.ProgId}"));
        Assert.False(KeyExists($@"{locations.ClassesKey}\{ApplicationKey}"));
        Assert.Null(ReadValue(locations.RegisteredApplicationsKey, ApplicationName));
    }

    [Fact]
    public void Register_FromAnotherLocation_LeavesNoStaleOrDuplicateEntries()
    {
        CreateService(ExecutablePath).Register();

        // As if an older version had also claimed an extension this one no longer handles.
        using (var supported = Registry.CurrentUser.CreateSubKey($@"{locations.ClassesKey}\{ApplicationKey}\SupportedTypes"))
        {
            supported.SetValue(RetiredExtension, string.Empty);
        }

        using (var associations = Registry.CurrentUser.CreateSubKey($@"{locations.CapabilitiesRootKey}\Capabilities\FileAssociations"))
        {
            associations.SetValue(RetiredExtension, FileAssociationService.ProgId);
        }

        CreateService(MovedExecutablePath).Register();

        Assert.Equal(DocumentFileTypes.MarkdownExtensions.Order(), ValueNames($@"{locations.ClassesKey}\{ApplicationKey}\SupportedTypes").Order());
        Assert.Equal(DocumentFileTypes.MarkdownExtensions.Order(), ValueNames($@"{locations.CapabilitiesRootKey}\Capabilities\FileAssociations").Order());
        Assert.Single(ValueNames(locations.RegisteredApplicationsKey));
        Assert.Single(ValueNames($@"{locations.ClassesKey}\{PreExistingExtension}\OpenWithProgids"));
        Assert.DoesNotContain(StringValuesBelow(sandboxRoot), value => value.Contains(ExecutablePath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Unregister_RemovesEverythingRegisterWrote()
    {
        var service = CreateService(ExecutablePath);
        service.Register();

        service.Unregister();

        Assert.False(service.IsRegistered);
        Assert.False(KeyExists($@"{locations.ClassesKey}\{FileAssociationService.ProgId}"));
        Assert.False(KeyExists($@"{locations.ClassesKey}\{ApplicationKey}"));
        Assert.False(KeyExists(locations.CapabilitiesRootKey));
        Assert.Null(ReadValue(locations.RegisteredApplicationsKey, ApplicationName));
        foreach (var extension in DocumentFileTypes.MarkdownExtensions)
        {
            Assert.False(KeyExists($@"{locations.ClassesKey}\{extension}"), extension);
        }

        Assert.Equal(2, shellNotifications);
    }

    [Fact]
    public void Unregister_KeepsWhatOtherAppsWroteForAnExtension()
    {
        var extensionKey = $@"{locations.ClassesKey}\{PreExistingExtension}";
        using (var extension = Registry.CurrentUser.CreateSubKey(extensionKey))
        {
            extension.SetValue(null, ForeignDefault);
            using var progIds = extension.CreateSubKey("OpenWithProgids");
            progIds.SetValue(ForeignProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        var service = CreateService(ExecutablePath);
        service.Register();
        service.Unregister();

        Assert.Equal(ForeignDefault, ReadDefault(extensionKey));
        Assert.Equal(new[] { ForeignProgId }, ValueNames($@"{extensionKey}\OpenWithProgids"));
    }

    [Theory]
    [InlineData(TestHostExecutablePath)]
    [InlineData(RenamedExecutablePath)]
    public void RegisterAndUnregister_RefuseAnyExecutableButTheViewer(string executablePath)
    {
        var service = CreateService(executablePath);

        Assert.Throws<InvalidOperationException>(service.Register);
        Assert.Throws<InvalidOperationException>(service.Unregister);

        Assert.False(KeyExists(sandboxRoot));
        Assert.Equal(0, shellNotifications);
    }

    [Fact]
    public void Synchronizer_InThisTestHost_ReportsTheRefusalAndWritesNothing()
    {
        using var settings = new SettingsService(new InMemorySettingsStore(new AppSettings()));
        var executablePath = Environment.ProcessPath ?? throw new InvalidOperationException("The test host path is unavailable.");
        var synchronizer = new FileAssociationSynchronizer(settings, CreateService(executablePath));

        synchronizer.Start();

        Assert.False(synchronizer.IsRegistered);
        Assert.NotNull(synchronizer.LastError);
        Assert.False(KeyExists(sandboxRoot));
    }

    [Fact]
    public void Unregister_WhenNothingIsRegistered_StillNotifiesTheShell()
    {
        var service = CreateService(ExecutablePath);

        service.Unregister();

        Assert.False(service.IsRegistered);
        Assert.Equal(1, shellNotifications);
    }

    private FileAssociationService CreateService(string executablePath) =>
        new(locations, executablePath, IconPath, () => shellNotifications++);

    private static string OpenCommand(string executablePath) => $"\"{executablePath}\" \"%1\"";

    private static string? ReadDefault(string keyPath) => ReadValue(keyPath, null);

    private static string? ReadValue(string keyPath, string? name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(name) as string;
    }

    private static string[] ValueNames(string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValueNames() ?? [];
    }

    private static bool KeyExists(string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key is not null;
    }

    private static List<string> StringValuesBelow(string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key is null)
        {
            return [];
        }

        var values = key.GetValueNames().Select(name => key.GetValue(name)).OfType<string>().ToList();
        foreach (var child in key.GetSubKeyNames())
        {
            values.AddRange(StringValuesBelow($@"{keyPath}\{child}"));
        }

        return values;
    }
}
