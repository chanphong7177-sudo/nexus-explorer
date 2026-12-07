namespace NexusExplorer.Models;

/// <summary>Result of listing a folder.</summary>
public sealed record FolderListing(IReadOnlyList<FileItem> Items, bool IsSample);
