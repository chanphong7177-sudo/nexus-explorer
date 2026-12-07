namespace NexusExplorer.Models;

/// <summary>
/// Persisted description of a browser tab, used to restore the session on the next launch.
/// The live tab is a <c>FileBrowserViewModel</c>. A tab in dual-pane mode also stores the
/// location and view mode of its second pane.
/// </summary>
public sealed record TabItem(
    string LocationKey,
    ViewMode ViewMode,
    string? SecondaryLocationKey = null,
    ViewMode? SecondaryViewMode = null);
