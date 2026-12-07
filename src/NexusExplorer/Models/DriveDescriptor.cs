namespace NexusExplorer.Models;

/// <summary>Snapshot of a volume detected on this machine.</summary>
public sealed record DriveDescriptor(
    string RootPath,
    string Label,
    DriveType DriveType,
    string? Format,
    long? TotalBytes,
    long? FreeBytes,
    bool IsReady)
{
    /// <summary>"C:" from "C:\".</summary>
    public string Letter => RootPath.TrimEnd('\\');

    public string DisplayName
    {
        get
        {
            var label = string.IsNullOrWhiteSpace(Label) ? DefaultLabel : Label;
            return $"{label} ({Letter})";
        }
    }

    public string DefaultLabel => DriveType switch
    {
        DriveType.Fixed => "Local Disk",
        DriveType.Removable => "Removable Disk",
        DriveType.Network => "Network Drive",
        DriveType.CDRom => "CD Drive",
        DriveType.Ram => "RAM Disk",
        _ => "Drive",
    };

    public double? UsagePercent =>
        TotalBytes is > 0 && FreeBytes is not null
            ? Math.Round(100.0 * (TotalBytes.Value - FreeBytes.Value) / TotalBytes.Value, 1)
            : null;
}
