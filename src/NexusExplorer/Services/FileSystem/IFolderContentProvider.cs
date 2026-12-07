namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// Produces the contents of a folder. The app registers <see cref="PhysicalFolderContentProvider"/>;
/// the abstraction lets later milestones add providers (archives, network, cloud) behind the same browser.
/// </summary>
public interface IFolderContentProvider
{
    /// <summary>True when items are generated and do not exist on disk.</summary>
    bool ProvidesSampleData { get; }

    Task<FolderListing> GetContentsAsync(Location location, CancellationToken cancellationToken);
}
