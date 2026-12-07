using System.Collections.Concurrent;

namespace NexusExplorer.Services.Search;

/// <summary>One direct child of the analyzed folder, with the total size of everything inside it.</summary>
public sealed record StorageEntry(string Name, string FullPath, bool IsFolder, long Bytes, int Files, int Folders, DateTimeOffset? Modified, FileCategory Category);

/// <summary>Total size of one kind of file (images, videos...) anywhere under the analyzed folder.</summary>
public sealed record StorageCategoryTotal(FileCategory Category, long Bytes, int Files);

public sealed record StorageReport(
    string Root,
    IReadOnlyList<StorageEntry> Entries,
    IReadOnlyList<StorageCategoryTotal> Categories,
    long TotalBytes,
    int TotalFiles,
    int TotalFolders,
    int Inaccessible,
    TimeSpan Elapsed);

public interface IStorageAnalyzer
{
    /// <summary>
    /// Measures every direct child of <paramref name="root"/> (folders recursively). Each child is
    /// reported through <paramref name="progress"/> as soon as it is measured, biggest folders last
    /// to finish, so the view can fill in while the scan runs.
    /// </summary>
    Task<StorageReport> AnalyzeAsync(string root, bool includeHidden, IProgress<StorageEntry> progress, CancellationToken cancellationToken);
}

/// <summary>
/// Sizes are logical file lengths (what Explorer shows as "Size"), not space on disk. Junctions and
/// symbolic links are not followed, so nothing is counted twice and the scan cannot loop.
/// </summary>
public sealed class StorageAnalyzer(IAppLogger log) : IStorageAnalyzer
{
    public Task<StorageReport> AnalyzeAsync(string root, bool includeHidden, IProgress<StorageEntry> progress, CancellationToken cancellationToken) =>
        Task.Run(() => Analyze(root, includeHidden, progress, cancellationToken), cancellationToken);

    private StorageReport Analyze(string root, bool includeHidden, IProgress<StorageEntry> progress, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var skip = (includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System) | FileAttributes.ReparsePoint;
        var categories = new ConcurrentDictionary<FileCategory, (long Bytes, int Files)>();
        var inaccessible = 0;
        var entries = new ConcurrentBag<StorageEntry>();

        var top = new DirectoryInfo(root);
        var children = top.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = skip }).ToList();

        // Files directly in the folder.
        foreach (var file in children.OfType<FileInfo>())
        {
            var category = FileTypeRegistry.Describe(file.Extension).Category;
            Add(categories, category, file.Length);
            var entry = new StorageEntry(file.Name, file.FullName, false, file.Length, 1, 0, file.LastWriteTime, category);
            // Not reported one by one: a folder with thousands of loose files would flood the UI.
            // They appear with the final report.
            entries.Add(entry);
        }

        // Folders in parallel: each walk is mostly waiting on the file system.
        Parallel.ForEach(children.OfType<DirectoryInfo>(), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, folder =>
        {
            long bytes = 0;
            int files = 0, folders = 0;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = skip, MaxRecursionDepth = 256 };
                foreach (var info in folder.EnumerateFileSystemInfos("*", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (info is FileInfo file)
                    {
                        bytes += file.Length;
                        files++;
                        Add(categories, FileTypeRegistry.Describe(file.Extension).Category, file.Length);
                    }
                    else
                    {
                        folders++;
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Interlocked.Increment(ref inaccessible);
                log.Warn($"Storage scan could not read {folder.FullName}: {ex.Message}");
            }

            var entry = new StorageEntry(folder.Name, folder.FullName, true, bytes, files, folders, folder.LastWriteTime, FileCategory.Folder);
            entries.Add(entry);
            progress.Report(entry);
        });

        var list = entries.OrderByDescending(e => e.Bytes).ToList();
        return new StorageReport(
            root,
            list,
            categories.Select(c => new StorageCategoryTotal(c.Key, c.Value.Bytes, c.Value.Files)).OrderByDescending(c => c.Bytes).ToList(),
            list.Sum(e => e.Bytes),
            list.Sum(e => e.Files),
            list.Sum(e => e.Folders + (e.IsFolder ? 1 : 0)),
            inaccessible,
            started.Elapsed);
    }

    private static void Add(ConcurrentDictionary<FileCategory, (long Bytes, int Files)> totals, FileCategory category, long bytes) =>
        totals.AddOrUpdate(category, (bytes, 1), (_, t) => (t.Bytes + bytes, t.Files + 1));
}
