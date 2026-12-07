namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// Lists real folders on disk. Enumeration runs on the thread pool, never on the UI thread.
/// Entries the user cannot read are skipped rather than failing the whole listing; a folder that
/// cannot be opened at all surfaces as an exception the browser turns into an error state.
/// </summary>
/// <remarks>
/// Only metadata is read (name, attributes, size, timestamps). File contents are never opened, so
/// cloud placeholders (OneDrive "online-only" files) are not downloaded by browsing.
/// </remarks>
public sealed class PhysicalFolderContentProvider(
    INavigationService navigation,
    ISettingsService settings,
    IAppLogger log) : IFolderContentProvider
{
    /// <summary>Attributes Windows Explorer hides unless "hidden items" is on.</summary>
    private const FileAttributes HiddenMask = FileAttributes.Hidden | FileAttributes.System;

    public bool ProvidesSampleData => false;

    public Task<FolderListing> GetContentsAsync(Location location, CancellationToken cancellationToken)
    {
        var path = location.Path
            ?? throw new InvalidOperationException($"“{location.Title}” is not a folder on disk.");
        var showHidden = settings.Current.ShowHiddenItems;

        return Task.Run(() => List(path, showHidden, cancellationToken), cancellationToken);
    }

    private FolderListing List(string path, bool showHidden, CancellationToken cancellationToken)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException($"The folder “{path}” does not exist or is not available.");
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
            IgnoreInaccessible = true,
            // Filter hidden/system ourselves so the setting can change without touching this object.
            AttributesToSkip = 0,
        };

        // IgnoreInaccessible would also swallow "access denied" on the folder itself and show it as
        // empty. Probe the first entry strictly so an unreadable folder surfaces as an error.
        using (var probe = directory.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).GetEnumerator())
        {
            probe.MoveNext();
        }

        var items = new List<FileItem>();
        var skipped = 0;

        foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var attributes = entry.Attributes;
                var isHidden = (attributes & HiddenMask) != 0;
                if (isHidden && !showHidden)
                {
                    continue;
                }

                items.Add(entry is DirectoryInfo folder
                    ? CreateFolder(folder, attributes, isHidden, navigation)
                    : CreateFile((FileInfo)entry, attributes, isHidden));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Entry vanished or its metadata is unreadable: skip it, keep the rest.
                skipped++;
            }
        }

        if (skipped > 0)
        {
            log.Warn($"Skipped {skipped} unreadable entries in {path}.");
        }

        return new FolderListing(items, IsSample: false);
    }

    /// <summary>Maps a folder to a <see cref="FileItem"/> (also used by search and the storage analyzer).</summary>
    public static FileItem CreateFolder(DirectoryInfo folder, FileAttributes attributes, bool isHidden, INavigationService navigation) => new()
    {
        Name = folder.Name,
        FullPath = folder.FullName,
        Kind = FileItemKind.Folder,
        Category = FileCategory.Folder,
        TypeName = (attributes & FileAttributes.ReparsePoint) != 0 ? "Folder link" : "File folder",
        DateModified = folder.LastWriteTime,
        DateCreated = folder.CreationTime,
        IsHidden = isHidden,
        IsReadOnly = (attributes & FileAttributes.ReadOnly) != 0,
        Target = navigation.FromPath(folder.FullName),
    };

    /// <summary>Maps a file to a <see cref="FileItem"/> (also used by search and the duplicate finder).</summary>
    public static FileItem CreateFile(FileInfo file, FileAttributes attributes, bool isHidden)
    {
        var extension = file.Extension;
        var (category, typeName) = FileTypeRegistry.Describe(extension);
        return new FileItem
        {
            Name = file.Name,
            FullPath = file.FullName,
            Kind = FileItemKind.File,
            Category = category,
            Extension = extension,
            TypeName = typeName,
            SizeBytes = file.Length,
            DateModified = file.LastWriteTime,
            DateCreated = file.CreationTime,
            IsHidden = isHidden,
            IsReadOnly = (attributes & FileAttributes.ReadOnly) != 0,
            Note = (attributes & FileAttributes.Offline) != 0 || (attributes & (FileAttributes)0x00400000) != 0
                ? "Online-only (cloud file)"
                : null,
        };
    }
}
