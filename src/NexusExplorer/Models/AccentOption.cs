using Windows.UI;

namespace NexusExplorer.Models;

/// <summary>A selectable accent color.</summary>
public sealed record AccentOption(string Key, string Name, Color Color)
{
    public static readonly IReadOnlyList<AccentOption> All =
    [
        new("indigo", "Nexus Indigo", Color.FromArgb(0xFF, 0x6D, 0x78, 0xF2)),
        new("azure", "Azure", Color.FromArgb(0xFF, 0x3D, 0x8B, 0xF2)),
        new("teal", "Teal", Color.FromArgb(0xFF, 0x1F, 0xA8, 0x9B)),
        new("emerald", "Emerald", Color.FromArgb(0xFF, 0x2F, 0xA6, 0x6A)),
        new("amber", "Amber", Color.FromArgb(0xFF, 0xD9, 0x90, 0x2B)),
        new("rose", "Rose", Color.FromArgb(0xFF, 0xE0, 0x56, 0x7F)),
        new("violet", "Violet", Color.FromArgb(0xFF, 0x9B, 0x6B, 0xF0)),
        new("graphite", "Graphite", Color.FromArgb(0xFF, 0x7D, 0x87, 0x98)),
    ];

    public static AccentOption Default => All[0];

    public static AccentOption Find(string? key) =>
        All.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase)) ?? Default;
}
