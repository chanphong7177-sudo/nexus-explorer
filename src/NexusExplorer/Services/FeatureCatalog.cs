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
    public static readonly PlannedFeature RealBrowsing = new(
        "Real folder browsing", 2,
        "Folder contents are sample data in this build. Browsing your actual files arrives in Milestone 2.");

    public static readonly PlannedFeature OpenFiles = new(
        "Opening files", 2,
        "This entry is sample data. Opening real files with their default app arrives together with real browsing.");

    public static readonly PlannedFeature FileOperations = new(
        "File operations", 3,
        "Copy, cut, paste, move, rename and delete arrive in Milestone 3, with progress and undo-safe handling.");

    public static readonly PlannedFeature CreateItems = new(
        "New files and folders", 3, "Creating files and folders arrives in Milestone 3.");

    public static readonly PlannedFeature DragAndDrop = new(
        "Drag and drop", 3, "Dragging files between folders and apps arrives in Milestone 3.");

    public static readonly PlannedFeature RichPreview = new(
        "Rich previews", 4, "Image, video, document and text previews with thumbnails arrive in Milestone 4.");

    public static readonly PlannedFeature DualPane = new(
        "Dual-pane browsing", 4, "Side-by-side panes arrive in Milestone 4.");

    public static readonly PlannedFeature AdvancedSearch = new(
        "Advanced search", 5,
        "The search box currently filters the visible folder by name. Indexed, recursive search arrives in Milestone 5.");
}
