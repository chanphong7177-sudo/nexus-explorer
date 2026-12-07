namespace NexusExplorer.Models;

/// <summary>
/// Persisted description of a browser tab, used to restore the session on the next launch.
/// The live tab is a <c>FileBrowserViewModel</c>.
/// </summary>
public sealed record TabItem(string LocationKey, ViewMode ViewMode);
