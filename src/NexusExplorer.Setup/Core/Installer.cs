using System.IO.Compression;
using NexusExplorer.Setup.Native;

namespace NexusExplorer.Setup.Core;

/// <param name="PreviousDirectory">Where the app is installed now, if anywhere. When it differs from
/// <paramref name="Directory"/>, the old copy is removed after the new one is in place (a move).</param>
internal sealed record InstallRequest(string Directory, bool DesktopShortcut, string? PreviousDirectory = null);

internal sealed record InstallResult(string Directory, long SizeBytes, bool WasUpdate);

/// <summary>
/// Installs the embedded payload.
/// <para>
/// The new files are unpacked into a sibling folder ("NEXUS Explorer.new-xxxx") first. Only when that worked
/// is the old folder renamed away and the new one renamed into place, so a failed or cancelled install never
/// leaves a half-updated app behind. User data (%LOCALAPPDATA%\NexusExplorer) is never touched.
/// </para>
/// </summary>
internal static class Installer
{
    private const int BufferSize = 1 << 20;

    /// <summary>Uncompressed size of the app.</summary>
    public static long PayloadSize()
    {
        using var stream = Payload.Open();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        return zip.Entries.Sum(e => e.Length);
    }

    public static InstallResult Install(InstallRequest request, IProgress<SetupProgress> progress, CancellationToken cancellationToken)
    {
        var directory = SafePaths.Normalize(request.Directory);
        SetupLog.Write($"Install {Product.Version} to {directory} (desktop shortcut: {request.DesktopShortcut})");

        InstallFolders.Validate(directory);
        AppProcesses.ThrowIfRunning(directory);

        // Moving to another folder: the old copy must not be running either, since it is removed at the end.
        var moveFrom = request.PreviousDirectory is { } prev && !SafePaths.SamePath(prev, directory)
                       && File.Exists(Path.Combine(prev, Product.AppExeName))
            ? SafePaths.Normalize(prev)
            : null;
        if (moveFrom is not null)
        {
            AppProcesses.ThrowIfRunning(moveFrom);
        }

        var parent = Path.GetDirectoryName(directory) ?? throw new SetupException($"Invalid folder: {directory}");
        Directory.CreateDirectory(parent);
        RemoveLeftovers(directory);

        using var stream = Payload.Open();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var total = zip.Entries.Sum(e => e.Length);
        EnsureFreeSpace(parent, total);

        var token = Guid.NewGuid().ToString("N")[..8];
        var staging = directory + ".new-" + token;
        try
        {
            Extract(zip, staging, total, progress, cancellationToken);
            if (!File.Exists(Path.Combine(staging, Product.AppExeName)))
            {
                throw new SetupException($"The setup file is damaged: {Product.AppExeName} is missing from it.");
            }
        }
        catch
        {
            SetupLog.Write("Unpacking stopped. Removing the partial copy.");
            FolderRemover.Delete(staging, null, string.Empty);
            throw;
        }

        // From here on the swap must finish or roll back. Cancel is no longer offered.
        progress.Report(new SetupProgress(1, "Finishing...", "Putting the new files in place", CanCancel: false));
        var wasUpdate = Directory.Exists(directory);
        string? previous = null;
        try
        {
            if (wasUpdate)
            {
                AppProcesses.ThrowIfRunning(directory);
                previous = directory + ".old-" + token;
                MoveFolder(directory, previous);
            }

            MoveFolder(staging, directory);
        }
        catch
        {
            if (previous is not null && Directory.Exists(previous) && !Directory.Exists(directory))
            {
                SetupLog.Write("Swap failed. Restoring the previous version.");
                Directory.Move(previous, directory);
            }

            FolderRemover.Delete(staging, null, string.Empty);
            throw;
        }

        if (previous is not null)
        {
            var removed = FolderRemover.Delete(previous, progress, "Removing the previous version...");
            if (removed.Failed.Count > 0)
            {
                // Harmless: the next install or uninstall removes it (see RemoveLeftovers).
                SetupLog.Write($"{removed.Failed.Count} file(s) of the previous version stay in {previous} for now.");
            }
        }

        if (moveFrom is not null)
        {
            RemoveMovedCopy(moveFrom, progress);
        }

        progress.Report(new SetupProgress(1, "Finishing...", "Creating shortcuts", CanCancel: false));
        var exe = Path.Combine(directory, Product.AppExeName);
        ShellLink.Create(Product.StartMenuShortcutPath, exe, directory, Product.Description);
        if (request.DesktopShortcut)
        {
            ShellLink.Create(Product.DesktopShortcutPath, exe, directory, Product.Description);
        }
        else
        {
            ShellLink.Delete(Product.DesktopShortcutPath);
        }

        InstalledProduct.Write(directory, total, request.DesktopShortcut);
        // Tell Explorer to refresh icons, so the Start menu shows the new shortcut right away.
        Win32.SHChangeNotify(Win32.SHCNE_ASSOCCHANGED, Win32.SHCNF_IDLIST, 0, 0);

        SetupLog.Write($"Install finished: {Format.Size(total)} in {directory}");
        return new InstallResult(directory, total, wasUpdate);
    }

    private static void Extract(ZipArchive zip, string staging, long total, IProgress<SetupProgress> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(staging);
        var root = SafePaths.Normalize(staging) + Path.DirectorySeparatorChar;
        var buffer = new byte[BufferSize];
        long done = 0;
        var files = 0;

        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
            // "Zip slip": refuse entries such as "..\..\evil.dll" that would land outside the staging folder.
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new SetupException($"The setup file is damaged: bad path \"{entry.FullName}\".");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    done += read;
                    var fraction = total == 0 ? 1 : (double)done / total;
                    progress.Report(new SetupProgress(
                        fraction,
                        $"Copying files... {fraction * 100:0}%",
                        Format.Middle(entry.FullName.Replace('/', '\\')),
                        CanCancel: true));
                }
            }

            File.SetLastWriteTime(target, entry.LastWriteTime.LocalDateTime);
            files++;
        }

        SetupLog.Write($"Unpacked {files} files ({Format.Size(done)}) to {staging}");
    }

    private static void MoveFolder(string from, string to)
    {
        try
        {
            Directory.Move(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SetupException(
                $"Windows would not let setup replace {from}. A file in it is probably open " +
                $"(for example {Product.Name} itself, or a terminal or editor using that folder). Close it and try again.", ex);
        }
    }

    /// <summary>The app moved to a new folder. Remove the old copy, but only if it still looks like ours.</summary>
    private static void RemoveMovedCopy(string oldDirectory, IProgress<SetupProgress> progress)
    {
        try
        {
            SafePaths.EnsureSafeAppDirectory(oldDirectory, mustContainApp: true);
            var removed = FolderRemover.Delete(oldDirectory, progress, "Removing the copy in the old folder...");
            SetupLog.Write($"Moved from {oldDirectory}: {removed.FilesDeleted} files removed, {removed.Failed.Count} left");
        }
        catch (Exception ex)
        {
            // The new install works either way. Leave the old folder for the user rather than fail.
            SetupLog.Write($"Could not remove the old copy in {oldDirectory}", ex);
        }
    }

    /// <summary>Removes ".new-*" and ".old-*" siblings left by an earlier install that was cut off.</summary>
    private static void RemoveLeftovers(string directory)
    {
        var parent = Path.GetDirectoryName(directory);
        if (parent is null || !Directory.Exists(parent))
        {
            return;
        }

        var name = Path.GetFileName(directory);
        foreach (var pattern in new[] { name + ".new-*", name + ".old-*" })
        {
            foreach (var leftover in Directory.EnumerateDirectories(parent, pattern))
            {
                SetupLog.Write($"Removing leftover folder {leftover}");
                FolderRemover.Delete(leftover, null, string.Empty);
            }
        }
    }

    private static void EnsureFreeSpace(string folder, long needed)
    {
        try
        {
            var root = Path.GetPathRoot(folder);
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            var free = new DriveInfo(root).AvailableFreeSpace;
            var margin = 64L * 1024 * 1024;
            if (free < needed + margin)
            {
                throw new SetupException(
                    $"Not enough free space on {root}. {Product.Name} needs {Format.Size(needed + margin)}, " +
                    $"and {Format.Size(free)} is free.");
            }
        }
        catch (SetupException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Network drives and odd mounts may not report space. Carry on; the copy itself will fail if it must.
            SetupLog.Write("Could not check free space", ex);
        }
    }
}
