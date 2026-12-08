namespace NexusExplorer.Services.Commands;

/// <summary>Keeps the Command Center's "recently used" list in settings.json.</summary>
public sealed class SettingsCommandUsageStore(ISettingsService settings) : ICommandUsageStore
{
    public IReadOnlyList<string> Load() => settings.Current.RecentCommands ?? [];

    public void Save(IReadOnlyList<string> ids)
    {
        settings.Current.RecentCommands = ids.ToList();
        settings.Save();
    }
}
