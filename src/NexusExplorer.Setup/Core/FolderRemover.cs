namespace NexusExplorer.Setup.Core;

/// <summary>
/// Deletes a folder tree file by file so progress can be shown and failures listed.
/// Junctions and symbolic links are removed as links. Their targets are never entered.
/// </summary>
internal static class FolderRemover
{
    public sealed record Result(int FilesDeleted, IReadOnlyList<string> Failed);

    public static Result Delete(string directory, IProgress<SetupProgress>? progress, string status, CancellationToken cancellationToken = default)
    {
        var failed = new List<string>();
        if (!Directory.Exists(directory))
        {
            return new Result(0, failed);
        }

        var files = new List<string>();
        var folders = new List<string>();
        Collect(new DirectoryInfo(directory), files, folders);

        var deleted = 0;
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[i];
            try
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }

                File.Delete(file);
                deleted++;
            }
            catch (Exception ex)
            {
                failed.Add(file);
                SetupLog.Write($"Could not delete {file}: {ex.Message}");
            }

            if (i % 16 == 0)
            {
                progress?.Report(new SetupProgress(
                    files.Count == 0 ? 1 : (double)i / files.Count,
                    status,
                    Format.Middle(Path.GetFileName(file)),
                    CanCancel: false));
            }
        }

        // Deepest folders first, then the root itself.
        folders.Sort((a, b) => b.Length.CompareTo(a.Length));
        folders.Add(directory);
        foreach (var folder in folders)
        {
            try
            {
                // Non-recursive: fails safely if anything is still inside. Removes a junction without touching its target.
                Directory.Delete(folder, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetupLog.Write($"Could not remove folder {folder}: {ex.Message}");
            }
        }

        return new Result(deleted, failed);
    }

    private static void Collect(DirectoryInfo root, List<string> files, List<string> folders)
    {
        foreach (var entry in root.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo dir)
            {
                folders.Add(dir.FullName);
                if ((dir.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    Collect(dir, files, folders);
                }
            }
            else
            {
                files.Add(entry.FullName);
            }
        }
    }
}
