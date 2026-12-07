using System.Reflection;

namespace NexusExplorer.Setup.Core;

/// <summary>Fixed facts about the product being installed: names, paths and registry keys.</summary>
internal static class Product
{
    public const string Name = "NEXUS Explorer";
    public const string Publisher = "NEXUS";
    public const string Description = "A fast, modern file explorer for Windows";

    /// <summary>The app's own exe inside the install folder.</summary>
    public const string AppExeName = "NexusExplorer.exe";

    /// <summary>Process name of the app (exe name without extension).</summary>
    public const string AppProcessName = "NexusExplorer";

    /// <summary>The uninstaller that the package script puts into the app folder.</summary>
    public const string UninstallerExeName = "Uninstall.exe";

    /// <summary>Name of the embedded app payload (see NexusExplorer.Setup.csproj).</summary>
    public const string PayloadResourceName = "NexusExplorer.Payload.zip";

    /// <summary>Per-user entry in Settings, Apps, Installed apps.</summary>
    public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NexusExplorer";

    /// <summary>Product version, taken from this assembly. Directory.Build.props sets it for the whole solution.</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>%LOCALAPPDATA%\Programs\NEXUS Explorer, the usual place for per-user apps.</summary>
    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);

    /// <summary>Settings, favorites, history and logs. Matches AppPaths.DataDirectory in the app.</summary>
    public static string UserDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusExplorer");

    public static string StartMenuShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk");

    public static string DesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk");

    private static string ReadVersion()
    {
        var assembly = typeof(Product).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // Strip the "+<commit hash>" that the SDK appends to the informational version.
            var plus = informational.IndexOf('+');
            var value = plus >= 0 ? informational[..plus] : informational;
            // "0.6.0-milestone6" reads badly in Installed apps. Keep the number only.
            var dash = value.IndexOf('-');
            return dash >= 0 ? value[..dash] : value;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
