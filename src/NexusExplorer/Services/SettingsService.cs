using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusExplorer.Services;

public interface ISettingsService
{
    AppSettings Current { get; }
    void Load();
    void Save();
}

/// <summary>Stores <see cref="AppSettings"/> as JSON. Writes are atomic (temp file + replace).</summary>
public sealed class JsonSettingsService(IAppLogger log) : ISettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();

    public AppSettings Current { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                Current = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            log.Warn("Settings file could not be read; using defaults.", ex);
            Current = new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            lock (_gate)
            {
                AppPaths.EnsureCreated();
                var temp = AppPaths.SettingsFile + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Current, Options));
                File.Move(temp, AppPaths.SettingsFile, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            log.Warn("Settings could not be saved.", ex);
        }
    }
}
