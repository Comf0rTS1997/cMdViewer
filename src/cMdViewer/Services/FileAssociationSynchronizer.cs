using System.IO;
using System.Security;
using cMdViewer.Core.Settings;

namespace cMdViewer.Services;

/// <summary>Keeps the Windows registration in step with the "register as Markdown viewer" setting.</summary>
public sealed class FileAssociationSynchronizer
{
    private readonly ISettingsService settings;
    private readonly IFileAssociationService associations;

    public FileAssociationSynchronizer(ISettingsService settings, IFileAssociationService associations)
    {
        this.settings = settings;
        this.associations = associations;
    }

    public event EventHandler? StatusChanged;

    public string? LastError { get; private set; }

    public bool IsRegistered => associations.IsRegistered;

    public void Start()
    {
        Synchronize();
        settings.Changed += (_, e) =>
        {
            if (e.Previous.RegisterFileAssociations != e.Current.RegisterFileAssociations)
            {
                Synchronize();
            }
        };
    }

    /// <summary>Re-applies the setting, which also repairs a registration whose executable path went stale.</summary>
    public void Synchronize()
    {
        try
        {
            var wanted = settings.Current.RegisterFileAssociations;
            if (wanted && !associations.IsRegistered)
            {
                associations.Register();
            }
            else if (!wanted && associations.HasRegistration)
            {
                associations.Unregister();
            }

            LastError = null;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
        {
            LastError = exception.Message;
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
