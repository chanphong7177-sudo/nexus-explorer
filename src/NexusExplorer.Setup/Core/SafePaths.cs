namespace NexusExplorer.Setup.Core;

/// <summary>
/// Guards against deleting or overwriting the wrong folder. Every folder the setup replaces or removes
/// passes through <see cref="EnsureSafeAppDirectory"/> first.
/// </summary>
internal static class SafePaths
{
    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static bool IsInside(string path, string directory)
    {
        var full = Normalize(path);
        var root = Normalize(directory);
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Throws unless <paramref name="directory"/> is a folder the setup may own: not a drive root, not a
    /// well-known Windows or user folder, and (when it already exists) either empty or an earlier install.
    /// </summary>
    public static void EnsureSafeAppDirectory(string directory, bool mustContainApp)
    {
        var full = Normalize(directory);

        if (Path.GetPathRoot(full) is { } root && SamePath(root, full))
        {
            throw new SetupException($"Refusing to use a drive root as the app folder: {full}");
        }

        foreach (var folder in ProtectedFolders())
        {
            if (!string.IsNullOrEmpty(folder) && SamePath(folder, full))
            {
                throw new SetupException($"Refusing to use a Windows or user folder as the app folder: {full}");
            }
        }

        if (!Directory.Exists(full))
        {
            if (mustContainApp)
            {
                throw new SetupException($"The app folder does not exist: {full}");
            }

            return;
        }

        var hasApp = File.Exists(Path.Combine(full, Product.AppExeName));
        if (mustContainApp && !hasApp)
        {
            throw new SetupException($"{full} does not look like a {Product.Name} folder ({Product.AppExeName} is missing), so nothing was deleted.");
        }

        if (!mustContainApp && !hasApp && Directory.EnumerateFileSystemEntries(full).Any())
        {
            throw new SetupException($"{full} already has other files in it. Choose an empty folder.");
        }
    }

    private static IEnumerable<string> ProtectedFolders()
    {
        Environment.SpecialFolder[] special =
        [
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.Programs,
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.CommonApplicationData,
        ];

        foreach (var folder in special)
        {
            yield return Environment.GetFolderPath(folder);
        }

        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        yield return Path.GetTempPath();
    }
}
