using System.ComponentModel;
using System.Diagnostics;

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

    /// <summary>Opens a file with its default app, exactly like double-clicking it in Windows Explorer.</summary>
    Task<LaunchResult> OpenFileAsync(string path);

    /// <summary>
    /// Opens Windows Explorer: with <paramref name="path"/> selected in its parent folder, or, when
    /// <paramref name="selectItem"/> is false, showing the contents of folder <paramref name="path"/>.
    /// </summary>
    Task<LaunchResult> RevealInExplorerAsync(string path, bool selectItem = true);
}

/// <summary>Outcome of handing a file to the shell.</summary>
public sealed record LaunchResult(bool Succeeded, string? Error = null)
{
    public static readonly LaunchResult Ok = new(true);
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

    public Task<LaunchResult> OpenFileAsync(string path) => Task.Run(() =>
    {
        if (!File.Exists(path))
        {
            return new LaunchResult(false, "The file no longer exists. It may have been moved or deleted.");
        }

        // UseShellExecute routes through ShellExecuteEx: file associations, "Open with" prompts,
        // shortcuts (.lnk) and SmartScreen / UAC behave the same as in Windows Explorer.
        return Launch(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
        }, path);
    });

    public Task<LaunchResult> RevealInExplorerAsync(string path, bool selectItem = true) => Task.Run(() =>
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return new LaunchResult(false, "The item no longer exists.");
        }

        var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        startInfo.ArgumentList.Add(selectItem ? $"/select,{path}" : path);
        return Launch(startInfo, path);
    });

    private LaunchResult Launch(ProcessStartInfo startInfo, string path)
    {
        try
        {
            using var _ = Process.Start(startInfo);
            log.Info($"Launched {path}.");
            return LaunchResult.Ok;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: the user dismissed a UAC or "Open with" prompt. Not an error.
            return LaunchResult.Ok;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155)
        {
            return new LaunchResult(false, "No app is associated with this file type.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            log.Warn($"Could not open {path}.", ex);
            return new LaunchResult(false, ex.Message);
        }
    }
}
