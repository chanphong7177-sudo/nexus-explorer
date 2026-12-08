namespace NexusExplorer.Services;

/// <summary>
/// Command line of this process.
/// <list type="bullet">
/// <item><c>NexusExplorer.exe</c>: the main window; restores the last session.</item>
/// <item><c>NexusExplorer.exe "D:\Folder"</c>: the main window, plus a tab for the folder.</item>
/// <item><c>NexusExplorer.exe --new-window ["D:\Folder"]</c>: an extra window (Ctrl+N). It opens only the
/// folder (or Home), does not save the session, and leaves update checks to the main window.</item>
/// </list>
/// </summary>
public sealed record LaunchOptions(bool IsSecondaryWindow, string? StartFolder)
{
    public const string NewWindowSwitch = "--new-window";

    public static LaunchOptions Current { get; } = Parse(Environment.GetCommandLineArgs().Skip(1).ToList());

    public static LaunchOptions Parse(IReadOnlyList<string> args)
    {
        var secondary = false;
        string? folder = null;
        foreach (var raw in args)
        {
            var arg = raw.Trim().Trim('"');
            if (string.Equals(arg, NewWindowSwitch, StringComparison.OrdinalIgnoreCase))
            {
                secondary = true;
            }
            else if (folder is null && arg.Length > 0 && !arg.StartsWith('-') && Path.IsPathFullyQualified(arg))
            {
                folder = arg;
            }
        }

        return new LaunchOptions(secondary, folder);
    }
}
