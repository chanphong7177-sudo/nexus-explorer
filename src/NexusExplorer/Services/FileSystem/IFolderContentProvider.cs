namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// Produces the contents of a folder. Milestone 1 ships <see cref="SampleFolderContentProvider"/>;
/// Milestone 2 adds a physical provider backed by the real file system and swaps the DI registration.
/// </summary>
public interface IFolderContentProvider
{
    /// <summary>True when items are generated and do not exist on disk.</summary>
    bool ProvidesSampleData { get; }

    Task<FolderListing> GetContentsAsync(Location location, CancellationToken cancellationToken);
}
