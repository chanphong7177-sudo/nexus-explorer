namespace NexusExplorer.Services.History;

/// <summary>
/// Wraps the file operation service so every delete, rename, new folder/file and Windows-dialog copy
/// or move is recorded in the history, wherever it was started (browser, cleanup, duplicates…).
/// </summary>
public sealed class RecordingFileOperationService(ShellFileOperationService inner, IOperationHistory history) : IFileOperationService
{
    public async Task<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.Now;
        var result = await inner.CopyAsync(sources, destinationFolder, cancellationToken);
        if (result.Succeeded)
        {
            var items = new List<OperationItem>();
            foreach (var source in sources.Select(Path.TrimEndingDirectorySeparator))
            {
                AddCopied(items, source, Path.Combine(destinationFolder, Path.GetFileName(source)));
            }

            Record(OperationKind.Copy, Title("Copy", sources, destinationFolder), started, items);
        }

        return result;
    }

    public async Task<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.Now;
        var result = await inner.MoveAsync(sources, destinationFolder, cancellationToken);
        if (result.Succeeded)
        {
            var items = sources
                .Select(Path.TrimEndingDirectorySeparator)
                .Select(s => (Source: s, Destination: Path.Combine(destinationFolder, Path.GetFileName(s))))
                .Where(p => !string.Equals(p.Source, p.Destination, StringComparison.OrdinalIgnoreCase) && Exists(p.Destination) && !Exists(p.Source))
                .Select(p => new OperationItem(p.Source, p.Destination))
                .ToList();
            Record(OperationKind.Move, Title("Move", sources, destinationFolder), started, items);
        }

        return result;
    }

    public async Task<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool useRecycleBin, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.Now;
        var result = await inner.DeleteAsync(paths, useRecycleBin, cancellationToken);
        var gone = paths.Select(Path.TrimEndingDirectorySeparator).Where(p => !Exists(p)).Select(p => new OperationItem(p, string.Empty)).ToList();
        if (gone.Count > 0)
        {
            var what = gone.Count == 1 ? $"“{Path.GetFileName(gone[0].Source)}”" : $"{gone.Count:N0} items";
            Record(useRecycleBin ? OperationKind.Recycle : OperationKind.DeletePermanently,
                useRecycleBin ? $"Delete {what} (Recycle Bin)" : $"Permanently delete {what}", started, gone);
        }

        return result;
    }

    public async Task<FileOperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.Now;
        var result = await inner.RenameAsync(path, newName, cancellationToken);
        var source = Path.TrimEndingDirectorySeparator(path);
        if (result.Succeeded && result.AffectedPaths is [var target] && !string.Equals(source, target, StringComparison.Ordinal))
        {
            Record(OperationKind.Rename, $"Rename “{Path.GetFileName(source)}” to “{Path.GetFileName(target)}”", started, [new OperationItem(source, target)]);
        }

        return result;
    }

    public async Task<FileOperationResult> CreateFolderAsync(string parentFolder, string name, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.Now;
        var result = await inner.CreateFolderAsync(parentFolder, name, cancellationToken);
        if (result.Succeeded && result.AffectedPaths is [var created])
        {
            Record(OperationKind.NewFolder, $"New folder “{Path.GetFileName(created)}”", started, [new OperationItem(string.Empty, created, IsFolder: true)]);
        }

        return result;
    }

    public async Task<FileOperationResult> CreateFileAsync(string parentFolder, string name, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.Now;
        var result = await inner.CreateFileAsync(parentFolder, name, cancellationToken);
        if (result.Succeeded && result.AffectedPaths is [var created])
        {
            Record(OperationKind.NewFile, $"New file “{Path.GetFileName(created)}”", started, [new OperationItem(string.Empty, created)]);
        }

        return result;
    }

    public string GetUniqueName(string parentFolder, string name) => inner.GetUniqueName(parentFolder, name);

    public string? ValidateName(string name) => inner.ValidateName(name);

    private void Record(OperationKind kind, string title, DateTimeOffset started, IReadOnlyList<OperationItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        history.Record(new OperationRecord { Kind = kind, Title = title, Started = started, Created = DateTimeOffset.Now, Items = items });
    }

    /// <summary>A copied file, or every file and folder inside a copied folder (so undo can check each one).</summary>
    private static void AddCopied(List<OperationItem> items, string source, string destination)
    {
        if (File.Exists(destination))
        {
            var info = new FileInfo(destination);
            items.Add(new OperationItem(source, destination, false, info.Length, info.LastWriteTimeUtc));
            return;
        }

        if (!Directory.Exists(destination))
        {
            return;
        }

        items.Add(new OperationItem(source, destination, IsFolder: true));
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var entry in new DirectoryInfo(destination).EnumerateFileSystemInfos("*", options))
        {
            if (items.Count >= OperationHistory.MaxItems)
            {
                break;
            }

            var relative = Path.GetRelativePath(destination, entry.FullName);
            items.Add(entry is FileInfo file
                ? new OperationItem(Path.Combine(source, relative), file.FullName, false, file.Length, file.LastWriteTimeUtc)
                : new OperationItem(Path.Combine(source, relative), entry.FullName, IsFolder: true));
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    internal static string Title(string verb, IReadOnlyList<string> sources, string destination)
    {
        var what = sources.Count == 1 ? $"“{Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0]))}”" : $"{sources.Count:N0} items";
        var where = Path.GetFileName(Path.TrimEndingDirectorySeparator(destination));
        return $"{verb} {what} to {(string.IsNullOrEmpty(where) ? destination : where)}";
    }
}

/// <summary>Turns finished transfers into history records.</summary>
public static class TransferHistory
{
    public static OperationRecord? From(TransferJob job)
    {
        var results = job.Results;
        if (results.Count == 0)
        {
            return null;
        }

        var items = new List<OperationItem>(results.Count);
        foreach (var r in results)
        {
            switch (r.Action)
            {
                case TransferItemAction.FolderCreated:
                    items.Add(new OperationItem(r.Source, r.Destination, IsFolder: true));
                    break;
                case TransferItemAction.Copied when job.Kind == TransferKind.Copy:
                    var info = new FileInfo(r.Destination);
                    items.Add(new OperationItem(r.Source, r.Destination, false, info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTimeUtc : default, r.ReplacedInRecycleBin));
                    break;
                default:
                    // Moved (or, in a move, copied but the original could not be deleted: undo removes nothing then).
                    if (r.Action == TransferItemAction.Moved)
                    {
                        items.Add(new OperationItem(r.Source, r.Destination, false, 0, default, r.ReplacedInRecycleBin));
                    }

                    break;
            }
        }

        return new OperationRecord
        {
            Kind = job.Kind == TransferKind.Copy ? OperationKind.Copy : OperationKind.Move,
            Title = job.Title + (job.State == TransferState.Completed ? string.Empty : $" ({job.State switch
            {
                TransferState.Cancelled => "cancelled part way",
                TransferState.Interrupted => "interrupted",
                _ => "with problems",
            }})"),
            Started = job.Started ?? job.Created,
            Created = DateTimeOffset.Now,
            Items = items,
        };
    }
}
