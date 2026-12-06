namespace cMdViewer.Services;

public interface IFileAssociationService
{
    /// <summary>True when the registration exists and opens files with this executable.</summary>
    bool IsRegistered { get; }

    /// <summary>True when a registration exists at all, whichever copy of the viewer it points at.</summary>
    bool HasRegistration { get; }

    void Register();

    void Unregister();
}
