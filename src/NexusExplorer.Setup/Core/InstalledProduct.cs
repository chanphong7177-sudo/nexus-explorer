using Microsoft.Win32;

namespace NexusExplorer.Setup.Core;

/// <summary>What the registry says about an existing per-user install.</summary>
internal sealed record InstalledProduct(string Location, string? Version, bool DesktopShortcut)
{
    private const string DesktopShortcutValue = "NexusDesktopShortcut";

    public static InstalledProduct? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Product.UninstallKeyPath);
            if (key?.GetValue("InstallLocation") is not string location || string.IsNullOrWhiteSpace(location))
            {
                return null;
            }

            var version = key.GetValue("DisplayVersion") as string;
            var desktop = key.GetValue(DesktopShortcutValue) is not int flag || flag != 0;
            return new InstalledProduct(location, version, desktop);
        }
        catch (Exception ex)
        {
            SetupLog.Write("Could not read the install entry", ex);
            return null;
        }
    }

    /// <summary>Writes the entry that makes the app show up in Settings, Apps, Installed apps.</summary>
    public static void Write(string installDirectory, long sizeBytes, bool desktopShortcut)
    {
        var exe = Path.Combine(installDirectory, Product.AppExeName);
        var uninstaller = Path.Combine(installDirectory, Product.UninstallerExeName);

        using var key = Registry.CurrentUser.CreateSubKey(Product.UninstallKeyPath, writable: true);
        key.SetValue("DisplayName", Product.Name);
        key.SetValue("DisplayVersion", Product.Version);
        key.SetValue("Publisher", Product.Publisher);
        key.SetValue("Comments", Product.Description);
        key.SetValue("DisplayIcon", exe + ",0");
        key.SetValue("InstallLocation", installDirectory);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeBytes / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue(DesktopShortcutValue, desktopShortcut ? 1 : 0, RegistryValueKind.DWord);

        if (File.Exists(uninstaller))
        {
            key.SetValue("UninstallString", $"\"{uninstaller}\" /uninstall");
            key.SetValue("QuietUninstallString", $"\"{uninstaller}\" /uninstall /quiet");
        }
        else
        {
            // A payload without Uninstall.exe (hand-made zip). The app still installs, but warn in the log.
            SetupLog.Write($"Warning: {Product.UninstallerExeName} is missing from the payload. Installed apps cannot remove it.");
        }
    }

    public static void Delete()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(Product.UninstallKeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            SetupLog.Write("Could not delete the install entry", ex);
        }
    }
}
