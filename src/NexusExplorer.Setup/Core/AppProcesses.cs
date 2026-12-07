using System.Diagnostics;

namespace NexusExplorer.Setup.Core;

/// <summary>Finds copies of the app that run from a given folder.</summary>
internal static class AppProcesses
{
    public static int CountRunningFrom(string directory)
    {
        var count = 0;
        foreach (var process in Process.GetProcessesByName(Product.AppProcessName))
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path is not null && SafePaths.IsInside(path, directory))
                    {
                        count++;
                    }
                }
                catch (Exception ex)
                {
                    // Usually an elevated copy we may not inspect. If it does run from the folder,
                    // the folder swap fails on locked files and the install rolls back safely.
                    SetupLog.Write($"Could not check process {process.Id}: {ex.Message}");
                }
            }
        }

        return count;
    }

    public static void ThrowIfRunning(string directory)
    {
        var count = CountRunningFrom(directory);
        if (count > 0)
        {
            throw new AppRunningException(count);
        }
    }
}
