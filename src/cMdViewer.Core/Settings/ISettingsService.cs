namespace cMdViewer.Core.Settings;

/// <summary>Holds the live settings and notifies listeners when they change.</summary>
public interface ISettingsService
{
    AppSettings Current { get; }

    event EventHandler<SettingsChangedEventArgs>? Changed;

    void Update(Func<AppSettings, AppSettings> change);

    void Flush();
}
