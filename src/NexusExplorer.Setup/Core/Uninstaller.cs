using System.Diagnostics;
using NexusExplorer.Setup.Native;

namespace NexusExplorer.Setup.Core;

internal sealed record UninstallResult(string Directory, int FilesDeleted, IReadOnlyList<string> Failed, bool UserDataRemoved);

/// <summary>
/// Removes the app: shortcuts, the Installed apps entry and the app folder. Settings, favorites and history
/// in %LOCALAPPDATA%\NexusExplorer stay unless the user asks to remove them (/purge or the check box).
/// </summary>
internal static class Uninstaller
{
    /// <summary>Where the app is installed: /dir=, then the registry, then the folder this exe runs from.</summary>
    public static string? FindInstallDirectory(SetupOptions options)
    {
        if (options.InstallDirectory is not null)
        {
            return SafePaths.Normalize(options.InstallDirectory);
        }

        if (InstalledProduct.Read() is { } installed)
        {
            return SafePaths.Normalize(installed.Location);
        }

        var exeFolder = Path.GetDirectoryName(Environment.ProcessPath);
        if (exeFolder is not null && File.Exists(Path.Combine(exeFolder, Product.AppExeName)))
        {
            return SafePaths.Normalize(exeFolder);
        }

        return null;
    }

    /// <summary>True when this exe lives inside the folder it must delete (the normal Uninstall.exe case).</summary>
    public static bool MustRelocate(SetupOptions options, string directory) =>
        !options.Relocated && Environment.ProcessPath is { } self && SafePaths.IsInside(self, directory);

    /// <summary>
    /// A running exe cannot delete itself, so copy it to %TEMP% and let the copy do the work.
    /// The copy removes itself when it is done (see <see cref="ScheduleCleanup"/>).
    /// </summary>
    public static Process Relocate(SetupOptions options, string directory)
    {
        var self = Environment.ProcessPath ?? throw new SetupException("Cannot find the uninstaller's own file.");
        var copy = Path.Combine(Path.GetTempPath(), $"NexusExplorer-Uninstall-{Guid.NewGuid():N}.exe");
        File.Copy(self, copy, overwrite: false);

        var start = new ProcessStartInfo(copy) { UseShellExecute = false };
        foreach (var argument in options.ToRelocatedArguments(directory))
        {
            start.ArgumentList.Add(argument);
        }

        SetupLog.Write($"Handing over to {copy}");
        return Process.Start(start) ?? throw new SetupException("Could not start the uninstaller copy.");
    }

    public static UninstallResult Uninstall(string directory, bool purgeUserData, IProgress<SetupProgress> progress, CancellationToken cancellationToken)
    {
        directory = SafePaths.Normalize(directory);
        SetupLog.Write($"Uninstall from {directory} (remove user data: {purgeUserData})");

        var exists = Directory.Exists(directory);
        if (exists)
        {
            SafePaths.EnsureSafeAppDirectory(directory, mustContainApp: true);
            AppProcesses.ThrowIfRunning(directory);
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new SetupProgress(0, "Removing shortcuts...", " ", CanCancel: false));
        ShellLink.Delete(Product.StartMenuShortcutPath);
        ShellLink.Delete(Product.DesktopShortcutPath);

        // Only drop the Installed apps entry if it belongs to this folder (or is already broken).
        var installed = InstalledProduct.Read();
        if (installed is null || SafePaths.SamePath(installed.Location, directory) || !Directory.Exists(installed.Location))
        {
            InstalledProduct.Delete();
        }

        var deleted = 0;
        var failed = new List<string>();
        if (exists)
        {
            var result = FolderRemover.Delete(directory, progress, "Removing files...");
            deleted = result.FilesDeleted;
            failed.AddRange(result.Failed);
        }

        var userDataRemoved = false;
        if (purgeUserData && Directory.Exists(Product.UserDataDirectory))
        {
            var result = FolderRemover.Delete(Product.UserDataDirectory, progress, "Removing settings and history...");
            deleted += result.FilesDeleted;
            failed.AddRange(result.Failed);
            userDataRemoved = result.Failed.Count == 0;
        }

        Win32.SHChangeNotify(Win32.SHCNE_ASSOCCHANGED, Win32.SHCNF_IDLIST, 0, 0);
        SetupLog.Write($"Uninstall finished: {deleted} files removed, {failed.Count} left");
        return new UninstallResult(directory, deleted, failed, userDataRemoved);
    }

    /// <summary>
    /// After this process exits, delete what could not be deleted while it ran: this temporary copy, and the
    /// original Uninstall.exe if the process that started us still had it open. Only those exact files are
    /// deleted, and the app folder only with a non-recursive rmdir, so nothing else can be lost.
    /// </summary>
    public static void ScheduleCleanup(string? directory)
    {
        var commands = new List<string> { "ping -n 4 127.0.0.1 >nul" };
        if (directory is not null && Directory.Exists(directory) && !File.Exists(Path.Combine(directory, Product.AppExeName)))
        {
            commands.Add($"del /f /q \"{Path.Combine(directory, Product.UninstallerExeName)}\"");
            commands.Add($"rmdir \"{directory}\"");
        }

        if (Environment.ProcessPath is { } self && SafePaths.IsInside(self, Path.GetTempPath()))
        {
            commands.Add($"del /f /q \"{self}\"");
        }

        if (commands.Count == 1)
        {
            return;
        }

        try
        {
            var start = new ProcessStartInfo("cmd.exe")
            {
                Arguments = "/d /c \"" + string.Join(" & ", commands) + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process.Start(start)?.Dispose();
            SetupLog.Write("Cleanup scheduled: " + start.Arguments);
        }
        catch (Exception ex)
        {
            SetupLog.Write("Could not schedule cleanup", ex);
        }
    }
}
