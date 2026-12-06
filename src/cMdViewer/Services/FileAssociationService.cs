using System.IO;
using cMdViewer.Core.Documents;
using Microsoft.Win32;

namespace cMdViewer.Services;

/// <summary>Registers the viewer for Markdown files under HKCU so no administrator rights are needed.</summary>
public sealed class FileAssociationService : IFileAssociationService
{
    public const string ProgId = AppIdentity.Name + ".Markdown";
    private const string ApplicationName = AppIdentity.Name;
    private const string ApplicationFileName = AppIdentity.ExecutableFileName;
    private const string ApplicationDescription = "A fast, lightweight Markdown viewer";
    private const string DocumentDescription = "Markdown Document";
    private const string OpenCommandPath = @"shell\open\command";
    private const string ApplicationsKeyName = "Applications";
    private const string DefaultIconKeyName = "DefaultIcon";
    private const string SupportedTypesKeyName = "SupportedTypes";
    private const string CapabilitiesKeyName = "Capabilities";
    private const string FileAssociationsKeyName = "FileAssociations";
    private const string OpenWithProgIdsKeyName = "OpenWithProgids";
    private const string FriendlyTypeNameValue = "FriendlyTypeName";
    private const string FriendlyAppNameValue = "FriendlyAppName";
    private const string ApplicationNameValue = "ApplicationName";
    private const string ApplicationDescriptionValue = "ApplicationDescription";

    private readonly FileAssociationLocations locations;
    private readonly string executablePath;
    private readonly string documentIconPath;
    private readonly Action notifyShell;

    public FileAssociationService(FileAssociationLocations locations, string executablePath, string documentIconPath, Action notifyShell)
    {
        this.locations = locations;
        this.executablePath = executablePath;
        this.documentIconPath = documentIconPath;
        this.notifyShell = notifyShell;
    }

    private string OpenCommand => $"\"{executablePath}\" \"%1\"";

    private string ProgIdKey => $@"{locations.ClassesKey}\{ProgId}";

    private string ApplicationKey => $@"{locations.ClassesKey}\{ApplicationsKeyName}\{ApplicationFileName}";

    private string CapabilitiesKey => $@"{locations.CapabilitiesRootKey}\{CapabilitiesKeyName}";

    public bool IsRegistered
    {
        get
        {
            using var command = Registry.CurrentUser.OpenSubKey($@"{ProgIdKey}\{OpenCommandPath}");
            return string.Equals(command?.GetValue(null) as string, OpenCommand, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool HasRegistration
    {
        get
        {
            using var progId = Registry.CurrentUser.OpenSubKey(ProgIdKey);
            return progId is not null;
        }
    }

    public void Register()
    {
        EnsureViewerExecutable();

        // Starting from empty keys means a registration made by another copy or version leaves nothing stale behind.
        DeleteOwnedKeys();
        WriteProgId();
        WriteApplicationEntry();
        WriteCapabilities();
        foreach (var extension in DocumentFileTypes.MarkdownExtensions)
        {
            using var progIds = Registry.CurrentUser.CreateSubKey($@"{locations.ClassesKey}\{extension}\{OpenWithProgIdsKeyName}");
            progIds.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        notifyShell();
    }

    public void Unregister()
    {
        EnsureViewerExecutable();
        foreach (var extension in DocumentFileTypes.MarkdownExtensions)
        {
            RemoveOpenWithProgId(extension);
        }

        DeleteOwnedKeys();
        using (var registered = Registry.CurrentUser.OpenSubKey(locations.RegisteredApplicationsKey, true))
        {
            registered?.DeleteValue(ApplicationName, false);
        }

        notifyShell();
    }

    // Any other host (a test runner, a renamed copy) would point Windows at the wrong program or remove the real registration.
    private void EnsureViewerExecutable()
    {
        var fileName = Path.GetFileName(executablePath);
        if (string.Equals(fileName, ApplicationFileName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException($"Only {ApplicationFileName} can change its Markdown file registration; this process runs as {fileName}.");
    }

    private void DeleteOwnedKeys()
    {
        Registry.CurrentUser.DeleteSubKeyTree(ProgIdKey, false);
        Registry.CurrentUser.DeleteSubKeyTree(ApplicationKey, false);
        Registry.CurrentUser.DeleteSubKeyTree(locations.CapabilitiesRootKey, false);
    }

    private void WriteProgId()
    {
        using var progId = Registry.CurrentUser.CreateSubKey(ProgIdKey);
        progId.SetValue(null, DocumentDescription);
        progId.SetValue(FriendlyTypeNameValue, DocumentDescription);
        using var icon = progId.CreateSubKey(DefaultIconKeyName);
        icon.SetValue(null, $"\"{documentIconPath}\"");
        using var command = progId.CreateSubKey(OpenCommandPath);
        command.SetValue(null, OpenCommand);
    }

    private void WriteApplicationEntry()
    {
        using var application = Registry.CurrentUser.CreateSubKey(ApplicationKey);
        application.SetValue(FriendlyAppNameValue, ApplicationName);
        using var command = application.CreateSubKey(OpenCommandPath);
        command.SetValue(null, OpenCommand);
        using var supported = application.CreateSubKey(SupportedTypesKeyName);
        foreach (var extension in DocumentFileTypes.MarkdownExtensions)
        {
            supported.SetValue(extension, string.Empty);
        }
    }

    private void WriteCapabilities()
    {
        using var capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesKey);
        capabilities.SetValue(ApplicationNameValue, ApplicationName);
        capabilities.SetValue(ApplicationDescriptionValue, ApplicationDescription);
        using var associations = capabilities.CreateSubKey(FileAssociationsKeyName);
        foreach (var extension in DocumentFileTypes.MarkdownExtensions)
        {
            associations.SetValue(extension, ProgId);
        }

        using var registered = Registry.CurrentUser.CreateSubKey(locations.RegisteredApplicationsKey);
        registered.SetValue(ApplicationName, CapabilitiesKey);
    }

    private void RemoveOpenWithProgId(string extension)
    {
        var extensionKey = $@"{locations.ClassesKey}\{extension}";
        var progIdsKey = $@"{extensionKey}\{OpenWithProgIdsKeyName}";
        using (var progIds = Registry.CurrentUser.OpenSubKey(progIdsKey, true))
        {
            progIds?.DeleteValue(ProgId, false);
        }

        RemoveIfEmpty(progIdsKey);
        RemoveIfEmpty(extensionKey);
    }

    // Only keys this service may have created are pruned, and only when nothing else lives in them.
    private static void RemoveIfEmpty(string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0)
        {
            return;
        }

        key.Close();
        Registry.CurrentUser.DeleteSubKey(keyPath, false);
    }
}
