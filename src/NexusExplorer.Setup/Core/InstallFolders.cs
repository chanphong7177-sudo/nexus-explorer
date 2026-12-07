namespace NexusExplorer.Setup.Core;

/// <summary>Turns a folder the user picked into the install folder, and checks it can be used.</summary>
internal static class InstallFolders
{
    /// <summary>
    /// Picking "D:\Apps" installs into "D:\Apps\NEXUS Explorer", like most installers. A folder that is
    /// empty, or already holds NEXUS, is used as it is.
    /// </summary>
    public static string Resolve(string picked)
    {
        var folder = SafePaths.Normalize(picked);
        if (string.Equals(Path.GetFileName(folder), Product.Name, StringComparison.OrdinalIgnoreCase))
        {
            return folder;
        }

        if (File.Exists(Path.Combine(folder, Product.AppExeName)))
        {
            return folder;
        }

        var isEmpty = Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any();
        return isEmpty && !IsProtected(folder) ? folder : Path.Combine(folder, Product.Name);
    }

    /// <summary>Throws a <see cref="SetupException"/> with a readable reason if the folder cannot be used.</summary>
    public static void Validate(string directory)
    {
        SafePaths.EnsureSafeAppDirectory(directory, mustContainApp: false);

        // Even when setup runs as administrator, the app updates itself later without admin rights,
        // and those updates would fail in these folders.
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows })
        {
            var root = Environment.GetFolderPath(special);
            if (!string.IsNullOrEmpty(root) && SafePaths.IsInside(directory, root))
            {
                throw new SetupException(
                    $"{Product.Name} installs per user and updates itself without administrator rights, " +
                    $"so it can't go in {root}. Choose a folder in your user folder or on another drive.");
            }
        }

        EnsureWritable(directory);
    }

    /// <summary>
    /// Writes and deletes a test file in the nearest folder that exists. Catches folders such as
    /// C:\Program Files, which need administrator rights that this per-user setup never asks for.
    /// </summary>
    public static void EnsureWritable(string directory)
    {
        var probe = directory;
        while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe))
        {
            probe = Path.GetDirectoryName(probe);
        }

        if (string.IsNullOrEmpty(probe))
        {
            throw new SetupException($"The drive for {directory} is not available.");
        }

        var test = Path.Combine(probe, $".nexus-write-test-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(test, []);
            File.Delete(test);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new SetupException(
                $"Setup can't write to {probe} without administrator rights. " +
                "Choose a folder in your user folder or on another drive.", ex);
        }
    }

    private static bool IsProtected(string folder)
    {
        try
        {
            SafePaths.EnsureSafeAppDirectory(folder, mustContainApp: false);
            return false;
        }
        catch (SetupException)
        {
            return true;
        }
    }
}
