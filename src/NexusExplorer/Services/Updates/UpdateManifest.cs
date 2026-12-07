using System.Text.Json.Serialization;

namespace NexusExplorer.Services.Updates;

/// <summary>
/// update.json, attached to every GitHub release by scripts/package.ps1. The app reads the one on the
/// latest release: https://github.com/&lt;repo&gt;/releases/latest/download/update.json
/// </summary>
public sealed class UpdateManifest
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("setupUrl")] public string SetupUrl { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("published")] public DateTimeOffset? Published { get; set; }
    [JsonPropertyName("notes")] public string? Notes { get; set; }
}

/// <summary>A verified installer waiting in %LOCALAPPDATA%\NexusExplorer\updates for the app to close.</summary>
public sealed class PendingUpdate
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";

    /// <summary>How many times the installer was started for this version. Stops retrying after a few.</summary>
    [JsonPropertyName("attempts")] public int Attempts { get; set; }
}
