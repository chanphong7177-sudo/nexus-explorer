namespace NexusExplorer.Services.History;

public sealed record UndoResult(OperationState State, string Message);

/// <summary>
/// Undoes a recorded operation as far as it is safe:
/// <list type="bullet">
/// <item>copy: each copy goes to the Recycle Bin, only if it is unchanged since; items it replaced come back from the Recycle Bin;</item>
/// <item>move and rename: items go back, only where their old place is free (moves across drives go through the Transfer Center);</item>
/// <item>batch rename: names go back, all or nothing;</item>
/// <item>Recycle Bin delete: items are restored from the Recycle Bin;</item>
/// <item>new folder or file: removed only if still empty (a file goes to the Recycle Bin).</item>
/// </list>
/// Nothing is overwritten and nothing is deleted permanently. What was left alone is listed in the message.
/// </summary>
public interface IUndoService
{
    Task<UndoResult> UndoAsync(OperationRecord record);
}

public sealed class UndoService(IOperationHistory history, IRecycleBin recycleBin, RecycleBinRestorer restorer, ITransferService transfers, IAppLogger log) : IUndoService
{
    // Items recycled by this undo itself must not be restored again: only entries deleted before it count.
    private DateTimeOffset _undoStarted;

    public async Task<UndoResult> UndoAsync(OperationRecord record)
    {
        if (!record.CanUndo)
        {
            return new UndoResult(record.State, record.Kind == OperationKind.DeletePermanently
                ? "Permanently deleted items can’t be brought back."
                : "This was already undone.");
        }

        var left = new List<string>();
        string? note = null;
        _undoStarted = DateTimeOffset.Now;
        try
        {
            switch (record.Kind)
            {
                case OperationKind.Copy:
                    await Task.Run(() => UndoCopy(record, left));
                    break;
                case OperationKind.Move:
                case OperationKind.Rename:
                    note = await Task.Run(() => UndoMove(record, left));
                    break;
                case OperationKind.BatchRename:
                    await UndoBatchRenameAsync(record, left);
                    break;
                case OperationKind.Recycle:
                    await Task.Run(() => Restore(record.Items.Select(i => i.Source), record.Started, left));
                    break;
                case OperationKind.NewFolder:
                case OperationKind.NewFile:
                    await Task.Run(() => UndoCreate(record, left));
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Undo of “{record.Title}” stopped.", ex);
            left.Add(ex.Message);
        }

        if (record.Items.Count >= OperationHistory.MaxItems)
        {
            left.Add($"Only the first {OperationHistory.MaxItems:N0} items were recorded; the rest were not undone.");
        }

        var undoneAny = left.Count < record.Items.Count || record.Items.Count == 0;
        record.State = left.Count == 0 ? OperationState.Undone : undoneAny ? OperationState.PartlyUndone : OperationState.Done;
        record.Message = left.Count == 0
            ? note
            : string.Join("\n", left.Take(6)) + (left.Count > 6 ? $"\n…and {left.Count - 6:N0} more." : string.Empty);
        if (record.State != OperationState.Done)
        {
            history.Update(record);
        }

        log.Info($"Undo of “{record.Title}”: {record.State}, {left.Count} item(s) left.");
        return new UndoResult(record.State, record.Message ?? "Undone.");
    }

    private void UndoCopy(OperationRecord record, List<string> left)
    {
        foreach (var item in record.Items.Where(i => !i.IsFolder).Reverse())
        {
            if (!File.Exists(item.Destination))
            {
                continue; // already gone
            }

            var now = new FileInfo(item.Destination);
            if (now.Length != item.Size || (item.ModifiedUtc != default && now.LastWriteTimeUtc != item.ModifiedUtc))
            {
                left.Add($"“{now.Name}” was changed after the copy, so it was kept.");
                continue;
            }

            if (recycleBin.Recycle(item.Destination) is { } error)
            {
                left.Add($"“{now.Name}”: {error}");
                continue;
            }

            if (item.ReplacedInRecycleBin && restorer.Restore(item.Destination, record.Started, _undoStarted) is { } restoreError)
            {
                left.Add($"The file “{now.Name}” replaced could not be restored: {restoreError}");
            }
        }

        RemoveEmptyFolders(record.Items.Where(i => i.IsFolder).Select(i => i.Destination), left);
    }

    private string? UndoMove(OperationRecord record, List<string> left)
    {
        var crossDrive = new List<OperationItem>();
        foreach (var item in record.Items.Where(i => !i.IsFolder).Reverse())
        {
            var name = Path.GetFileName(item.Destination);
            var exists = File.Exists(item.Destination) || Directory.Exists(item.Destination);
            if (!exists)
            {
                left.Add($"“{name}” is no longer where it was moved to.");
                continue;
            }

            if (File.Exists(item.Source) || Directory.Exists(item.Source))
            {
                left.Add($"Something named “{Path.GetFileName(item.Source)}” is in its old place now, so “{name}” stayed.");
                continue;
            }

            if (!SameVolume(item.Source, item.Destination))
            {
                crossDrive.Add(item);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(item.Source)!);
            if (Directory.Exists(item.Destination))
            {
                Directory.Move(item.Destination, item.Source);
            }
            else
            {
                File.Move(item.Destination, item.Source, overwrite: false);
            }

            if (item.ReplacedInRecycleBin && restorer.Restore(item.Destination, record.Started, _undoStarted) is { } restoreError)
            {
                left.Add($"The item “{name}” replaced could not be restored: {restoreError}");
            }
        }

        RemoveEmptyFolders(record.Items.Where(i => i.IsFolder).Select(i => i.Destination), left);
        if (crossDrive.Count == 0)
        {
            return null;
        }

        // Back across drives: the Transfer Center copies them back and asks about any conflict.
        foreach (var group in crossDrive.GroupBy(i => Path.GetDirectoryName(i.Source)!, StringComparer.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(group.Key);
            transfers.Enqueue(TransferKind.Move, [.. group.Select(i => i.Destination)], group.Key);
        }

        return $"{crossDrive.Count:N0} item(s) on another drive are being moved back in the Transfer Center.";
    }

    private async Task UndoBatchRenameAsync(OperationRecord record, List<string> left)
    {
        var plan = new List<RenamePlanItem>();
        foreach (var item in record.Items)
        {
            if (!File.Exists(item.Destination) && !Directory.Exists(item.Destination))
            {
                left.Add($"“{Path.GetFileName(item.Destination)}” is no longer there.");
                continue;
            }

            plan.Add(new RenamePlanItem(item.Destination, Path.GetFileName(item.Destination), Path.GetFileName(item.Source), null));
        }

        // Old names taken by something else (not part of this rename) block the whole undo.
        var renamed = new HashSet<string>(plan.Select(p => p.Path), StringComparer.OrdinalIgnoreCase);
        var blocked = record.Items
            .Where(i => !renamed.Contains(i.Source) && (File.Exists(i.Source) || Directory.Exists(i.Source)))
            .Select(i => Path.GetFileName(i.Source))
            .ToList();
        if (blocked.Count > 0)
        {
            left.AddRange(blocked.Select(b => $"“{b}” is taken by another item, so no names were changed back."));
            return;
        }

        var result = await BatchRenamer.ApplyAsync(plan, log);
        if (result.Error is not null)
        {
            left.Add(result.Error);
        }
    }

    private void Restore(IEnumerable<string> originals, DateTimeOffset since, List<string> left)
    {
        // A little slack: the clock is read just before the delete starts.
        var from = since - TimeSpan.FromMinutes(1);
        foreach (var original in originals)
        {
            if (restorer.Restore(original, from, _undoStarted) is { } error)
            {
                left.Add($"“{Path.GetFileName(original)}”: {error}");
            }
        }
    }

    private void UndoCreate(OperationRecord record, List<string> left)
    {
        foreach (var item in record.Items)
        {
            var name = Path.GetFileName(item.Destination);
            if (record.Kind == OperationKind.NewFolder)
            {
                if (!Directory.Exists(item.Destination))
                {
                    continue;
                }

                if (Directory.EnumerateFileSystemEntries(item.Destination).Any())
                {
                    left.Add($"“{name}” is not empty any more, so it was kept.");
                    continue;
                }

                Directory.Delete(item.Destination);
            }
            else if (File.Exists(item.Destination))
            {
                if (new FileInfo(item.Destination).Length > 0)
                {
                    left.Add($"“{name}” has content now, so it was kept.");
                }
                else if (recycleBin.Recycle(item.Destination) is { } error)
                {
                    left.Add($"“{name}”: {error}");
                }
            }
        }
    }

    private static void RemoveEmptyFolders(IEnumerable<string> folders, List<string> left)
    {
        foreach (var folder in folders.OrderByDescending(f => f.Length))
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add($"The folder “{Path.GetFileName(folder)}” could not be removed: {ex.Message}");
            }
        }
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);
}
