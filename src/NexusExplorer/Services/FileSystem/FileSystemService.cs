namespace NexusExplorer.Services.FileSystem;

public interface IFileSystemService
{
    /// <summary>True while folder contents come from the sample provider.</summary>
    bool IsFolderContentSample { get; }

    /// <summary>Detects local volumes (real data, read-only).</summary>
    Task<IReadOnlyList<DriveDescriptor>> GetDrivesAsync(CancellationToken cancellationToken = default);

    Task<FolderListing> GetFolderContentsAsync(Location location, CancellationToken cancellationToken = default);

    /// <summary>True when the path exists on disk (read-only check, used for libraries and favorites).</summary>
    Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>
/// Facade over the file system. Drive detection is real; folder listings are delegated to the
/// registered <see cref="IFolderContentProvider"/>. All disk access runs off the UI thread.
/// </summary>
public sealed class FileSystemService(IFolderContentProvider provider, INavigationService navigation, IAppLogger log) : IFileSystemService
{
    public bool IsFolderContentSample => provider.ProvidesSampleData;

    public Task<IReadOnlyList<DriveDescriptor>> GetDrivesAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<DriveDescriptor>>(() =>
        {
            var result = new List<DriveDescriptor>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var ready = drive.IsReady;
                    result.Add(new DriveDescriptor(
                        drive.RootDirectory.FullName,
                        ready ? drive.VolumeLabel : string.Empty,
                        drive.DriveType,
                        ready ? drive.DriveFormat : null,
                        ready ? drive.TotalSize : null,
                        ready ? drive.AvailableFreeSpace : null,
                        ready));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log.Warn($"Drive {drive.Name} could not be read.", ex);
                    result.Add(new DriveDescriptor(drive.Name, string.Empty, drive.DriveType, null, null, null, false));
                }
            }

            navigation.RegisterDrives(result);
            return result;
        }, cancellationToken);

    public Task<FolderListing> GetFolderContentsAsync(Location location, CancellationToken cancellationToken = default) =>
        provider.GetContentsAsync(location, cancellationToken);

    public Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => Directory.Exists(path), cancellationToken);
}
