namespace NexusExplorer.Services;

/// <summary>A capability that is designed for but intentionally not implemented in this milestone.</summary>
public sealed record PlannedFeature(string Name, int Milestone, string Description)
{
    public string Badge => $"Milestone {Milestone}";
    public string ToolTip => $"{Name}: coming in Milestone {Milestone}";
}

/// <summary>
/// Single source of truth for features that the UI shows as disabled / "coming later".
/// Remove an entry here when the feature ships and wire the real implementation.
/// </summary>
public static class FeatureCatalog
{
    public static readonly PlannedFeature RichPreview = new(
        "Rich previews", 4, "Image, video, document and text previews with thumbnails arrive in Milestone 4.");

    public static readonly PlannedFeature DualPane = new(
        "Dual-pane browsing", 4, "Side-by-side panes arrive in Milestone 4.");

    public static readonly PlannedFeature AdvancedSearch = new(
        "Advanced search", 5,
        "The search box currently filters the visible folder by name. Indexed, recursive search arrives in Milestone 5.");
}
