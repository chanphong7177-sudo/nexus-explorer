namespace NexusExplorer.Setup.Core;

/// <summary>
/// Command line options. Switches may start with '/', '-' or '--' and are not case sensitive.
/// </summary>
/// <remarks>
/// <code>
/// Setup.exe                     Install with the setup window.
/// Setup.exe /quiet              Install with no window. Exit code tells the result.
/// Setup.exe /quiet /launch      Install silently, then open the app.
/// Setup.exe /nodesktop          Do not create a desktop shortcut.
/// Setup.exe /dir="D:\Apps\NEXUS Explorer"   Install somewhere else.
/// Uninstall.exe                 Remove the app with a confirmation window.
/// Uninstall.exe /quiet          Remove the app silently. Settings are kept.
/// Uninstall.exe /quiet /purge   Remove the app and its settings, favorites and history.
/// /log="C:\temp\setup.log"     Write the log somewhere else (default: %TEMP%\NexusExplorer-Setup.log).
/// </code>
/// </remarks>
internal sealed record SetupOptions
{
    public bool Quiet { get; init; }
    public bool Uninstall { get; init; }
    public bool NoDesktopShortcut { get; init; }
    public bool Launch { get; init; }
    public bool Purge { get; init; }
    public bool ShowHelp { get; init; }
    public string? InstallDirectory { get; init; }
    public string? LogPath { get; init; }

    /// <summary>
    /// Wait for this process to exit before doing anything. The app's updater passes its own id, then exits.
    /// </summary>
    public int? WaitForProcessId { get; init; }

    /// <summary>Internal: this process is a temporary copy of Uninstall.exe, started from %TEMP%.</summary>
    public bool Relocated { get; init; }

    public static SetupOptions Parse(IReadOnlyList<string> args)
    {
        var options = new SetupOptions();
        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var arg = raw.Trim();
            if (!(arg.StartsWith('/') || arg.StartsWith('-')))
            {
                throw new SetupUsageException($"Unknown argument: {raw}");
            }

            arg = arg.TrimStart('/', '-');
            string name = arg;
            string? value = null;
            var separator = arg.IndexOfAny(['=', ':']);
            // "dir:C:\x" would split at the drive colon, so only split on ':' when it comes first.
            if (separator > 0)
            {
                name = arg[..separator];
                value = arg[(separator + 1)..].Trim().Trim('"');
            }

            options = name.ToLowerInvariant() switch
            {
                "quiet" or "q" or "silent" or "s" => options with { Quiet = true },
                "uninstall" or "u" or "x" => options with { Uninstall = true },
                "nodesktop" or "nodesktopshortcut" => options with { NoDesktopShortcut = true },
                "launch" or "run" => options with { Launch = true },
                "purge" or "removeuserdata" => options with { Purge = true },
                "help" or "?" or "h" => options with { ShowHelp = true },
                "relocated" => options with { Relocated = true },
                "dir" or "installdir" or "d" => options with { InstallDirectory = RequirePath(name, value) },
                "log" => options with { LogPath = RequirePath(name, value) },
                "waitpid" => options with { WaitForProcessId = int.TryParse(value, out var pid) && pid > 0
                    ? pid
                    : throw new SetupUsageException("/waitpid needs a process id, for example /waitpid=1234") },
                _ => throw new SetupUsageException($"Unknown option: {raw}"),
            };
        }

        return options;
    }

    /// <summary>Arguments for the temporary copy of the uninstaller (see Uninstaller.Relocate).</summary>
    public IEnumerable<string> ToRelocatedArguments(string installDirectory)
    {
        yield return "/uninstall";
        yield return "/relocated";
        yield return "/dir=" + installDirectory;
        if (Quiet) yield return "/quiet";
        if (Purge) yield return "/purge";
        if (LogPath is not null) yield return "/log=" + LogPath;
    }

    public const string UsageText =
        "Install:\n" +
        "  /quiet          Install with no window\n" +
        "  /launch         Open the app after a quiet install\n" +
        "  /nodesktop      Skip the desktop shortcut\n" +
        "  /dir=<folder>   Install somewhere else\n" +
        "  /waitpid=<id>   Wait for that process to exit first (used by app updates)\n\n" +
        "Uninstall:\n" +
        "  /uninstall      Remove the app\n" +
        "  /quiet          Remove with no window\n" +
        "  /purge          Also delete settings, favorites and history\n\n" +
        "Both:\n" +
        "  /log=<file>     Log file (default %TEMP%\\NexusExplorer-Setup.log)\n\n" +
        "Exit codes: 0 done, 1 failed, 2 cancelled, 3 app is running, 87 bad arguments.";

    private static string RequirePath(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new SetupUsageException($"/{name} needs a value, for example /{name}=\"C:\\Folder\"");
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(value));
    }
}

/// <summary>Bad command line.</summary>
internal sealed class SetupUsageException(string message) : Exception(message);
