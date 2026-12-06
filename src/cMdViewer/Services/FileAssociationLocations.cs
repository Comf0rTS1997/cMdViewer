namespace cMdViewer.Services;

/// <summary>HKCU sub-key paths the association writes to; tests point these at a scratch location.</summary>
public sealed record FileAssociationLocations(string ClassesKey, string CapabilitiesRootKey, string RegisteredApplicationsKey)
{
    public static FileAssociationLocations Production { get; } = new(
        @"Software\Classes",
        $@"Software\{AppIdentity.Name}",
        @"Software\RegisteredApplications");
}
