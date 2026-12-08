namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// Recognizes Windows and program folders that NEXUS Explorer must not index, clean or operate on
/// in bulk. Checks paths only; it never touches the disk.
/// </summary>
public static class SystemPathGuard
{
    /// <summary>Folder names that belong to Windows on any drive.</summary>
    public static IReadOnlySet<string> SystemFolderNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Config.Msi", "Recovery", "WindowsApps", "$WinREAgent",
        "$SysReset", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "WpSystem", "MSOCache",
    };

    private static readonly string[] ProtectedRoots = BuildProtectedRoots();

    private static string[] BuildProtectedRoots()
    {
        var roots = new List<string>();
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.Windows,
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.CommonApplicationData,
                 })
        {
            var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (!string.IsNullOrEmpty(path))
            {
                roots.Add(Path.TrimEndingDirectorySeparator(path));
            }
        }

        // The app's own database and logs: indexing them would index the index.
        roots.Add(Path.TrimEndingDirectorySeparator(AppPaths.DataDirectory));
        return [.. roots.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// True for Windows, Program Files, ProgramData, the app's data folder, and any path that goes
    /// through a Windows-owned folder such as $Recycle.Bin or System Volume Information.
    /// </summary>
    public static bool IsSystemLocation(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        foreach (var root in ProtectedRoots)
        {
            if (Search.SearchScope.IsSameOrInside(full, root))
            {
                return true;
            }
        }

        foreach (var segment in full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (SystemFolderNames.Contains(segment))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Explains why <paramref name="path"/> is protected, for messages. Null when it is not.</summary>
    public static string? DescribeProtection(string path) =>
        IsSystemLocation(path)
            ? $"“{path}” is a Windows or program folder. NEXUS Explorer leaves it alone so nothing there is changed by accident."
            : null;
}
