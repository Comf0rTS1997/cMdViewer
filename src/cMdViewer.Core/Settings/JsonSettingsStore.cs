using System.Text.Json;
using System.Text.Json.Serialization;

namespace cMdViewer.Core.Settings;

/// <summary>Stores settings as JSON, replacing the file atomically so a crash never leaves it half-written.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string filePath;

    public JsonSettingsStore(string filePath)
    {
        this.filePath = filePath;
    }

    public AppSettings Load()
    {
        if (!File.Exists(filePath))
        {
            return new AppSettings();
        }

        try
        {
            using var stream = File.OpenRead(filePath);
            var settings = JsonSerializer.Deserialize<AppSettings>(stream, SerializerOptions);
            return (settings ?? new AppSettings()).Normalize();
        }
        catch (JsonException)
        {
            // A corrupt file must not block startup; defaults replace it on the next save.
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = filePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings.Normalize(), SerializerOptions));
        File.Move(temporaryPath, filePath, overwrite: true);
    }
}
