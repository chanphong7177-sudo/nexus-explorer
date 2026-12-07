using System.Diagnostics;
using NexusExplorer.Setup.Core;
using NexusExplorer.Setup.Native;
using NexusExplorer.Setup.Ui;
using static NexusExplorer.Setup.Native.TaskDialogInterop;

namespace NexusExplorer.Setup;

/// <summary>The install path through the program: windows in normal mode, none with /quiet.</summary>
internal static class InstallFlow
{
    private const int InstallButton = Dialogs.FirstCustomButtonId;
    private const int RetryButton = Dialogs.FirstCustomButtonId + 1;
    private const int ChangeFolderButton = Dialogs.FirstCustomButtonId + 2;

    public static int Run(SetupOptions options)
    {
        var existing = InstalledProduct.Read();
        var directory = options.InstallDirectory ?? existing?.Location ?? Product.DefaultInstallDirectory;
        var desktop = !options.NoDesktopShortcut && (existing?.DesktopShortcut ?? true);

        return options.Quiet
            ? RunQuiet(options, directory, desktop)
            : RunInteractive(directory, desktop, existing);
    }

    private static int RunQuiet(SetupOptions options, string directory, bool desktop)
    {
        try
        {
            var previous = InstalledProduct.Read()?.Location;
            var result = Installer.Install(new InstallRequest(directory, desktop, previous), new LatestProgress(), CancellationToken.None);
            if (options.Launch)
            {
                Launch(result.Directory);
            }

            return ExitCodes.Success;
        }
        catch (AppRunningException ex)
        {
            SetupLog.Write(ex.Message);
            return ExitCodes.AppRunning;
        }
        catch (Exception ex)
        {
            SetupLog.Write("Install failed", ex);
            return ExitCodes.Failed;
        }
    }

    private static int RunInteractive(string initialDirectory, bool desktop, InstalledProduct? existing)
    {
        var size = Installer.PayloadSize();
        var directory = initialDirectory;

        string instruction;
        if (existing is null)
        {
            instruction = $"Install {Product.Name} {Product.Version}";
        }
        else if (existing.Version == Product.Version)
        {
            instruction = $"Reinstall {Product.Name} {Product.Version}";
        }
        else
        {
            instruction = $"Update {Product.Name} from {existing.Version ?? "an older version"} to {Product.Version}";
        }

        string Describe(string folder)
        {
            var text =
                $"{Product.Name} is installed for your Windows account only. It does not need administrator rights.\n\n" +
                $"Folder:  {folder}\n" +
                $"Space needed:  {Format.Size(size)}";
            if (existing is not null && !SafePaths.SamePath(existing.Location, folder))
            {
                text += $"\n\nThe current copy in {existing.Location} is moved here.";
            }

            return text;
        }

        bool OnButton(nint hwnd, int button)
        {
            if (button != ChangeFolderButton)
            {
                return false;
            }

            var picked = FolderPicker.Pick(hwnd, $"Choose where to install {Product.Name}", directory);
            if (picked is null)
            {
                return true;
            }

            try
            {
                var candidate = InstallFolders.Resolve(picked);
                InstallFolders.Validate(candidate);
                directory = candidate;
                SetupLog.Write($"Install folder changed to {directory}");
                Dialogs.SetContent(hwnd, Describe(directory));
            }
            catch (SetupException ex)
            {
                Dialogs.ShowWarningOver(hwnd, "Choose another folder", ex.Message);
            }

            return true;
        }

        var confirm = Dialogs.Show(new DialogPage
        {
            Instruction = instruction,
            Content = Describe(directory),
            Buttons =
            [
                new DialogButton(ChangeFolderButton, "&Change folder..."),
                new DialogButton(InstallButton, existing is null ? "&Install" : "&Update"),
            ],
            CommonButtons = CommonButtons.Cancel,
            DefaultButton = InstallButton,
            VerificationText = "Create a &desktop shortcut",
            VerificationChecked = desktop,
            Footer = existing is null
                ? "A Start menu shortcut is always created. Remove the app any time from Settings > Apps."
                : "Your settings, favorites and history are kept.",
            FooterIcon = DialogIcon.Information,
            Width = 300,
            OnButtonClicked = OnButton,
        });

        if (confirm.Button != InstallButton)
        {
            SetupLog.Write("Install cancelled at the first page.");
            return ExitCodes.Cancelled;
        }

        var request = new InstallRequest(directory, confirm.VerificationChecked, existing?.Location);
        while (true)
        {
            InstallResult? result = null;
            var outcome = Dialogs.RunWithProgress(
                new DialogPage
                {
                    Instruction = existing is null ? $"Installing {Product.Name}..." : $"Updating {Product.Name}...",
                    Content = "Preparing...\n ",
                    CommonButtons = CommonButtons.Cancel,
                    Width = 280,
                },
                (progress, token) => result = Installer.Install(request, progress, token));

            if (outcome.Cancelled)
            {
                SetupLog.Write("Install cancelled during copy.");
                Dialogs.ShowMessage(DialogIcon.Information, "Setup was cancelled",
                    existing is null
                        ? $"{Product.Name} was not installed. Nothing was changed."
                        : $"Your installed version ({existing.Version}) was left as it was.");
                return ExitCodes.Cancelled;
            }

            if (outcome.Error is AppRunningException running)
            {
                var retry = Dialogs.Show(new DialogPage
                {
                    Icon = DialogIcon.Warning,
                    Instruction = $"{Product.Name} is open",
                    Content = $"Close every {Product.Name} window ({running.Count} open), then click Try again.",
                    Buttons = [new DialogButton(RetryButton, "&Try again")],
                    CommonButtons = CommonButtons.Cancel,
                    DefaultButton = RetryButton,
                });
                if (retry.Button == RetryButton)
                {
                    continue;
                }

                return ExitCodes.AppRunning;
            }

            if (outcome.Error is not null)
            {
                SetupLog.Write("Install failed", outcome.Error);
                Dialogs.ShowMessage(DialogIcon.Error, "Setup could not finish",
                    (outcome.Error is SetupException ? outcome.Error.Message : "Something went wrong while copying the app.") +
                    (existing is null ? "" : $"\n\nYour installed version ({existing.Version}) was left as it was."),
                    $"{outcome.Error.GetType().Name}: {outcome.Error.Message}\n\nLog: {SetupLog.FilePath}");
                return ExitCodes.Failed;
            }

            return Finish(result!, request.DesktopShortcut);
        }
    }

    private static int Finish(InstallResult result, bool desktop)
    {
        var done = Dialogs.Show(new DialogPage
        {
            Instruction = result.WasUpdate ? $"{Product.Name} is up to date" : $"{Product.Name} is installed",
            Content = desktop
                ? "Open it from the Start menu or the shortcut on your desktop."
                : "Open it from the Start menu.",
            CommonButtons = CommonButtons.Close,
            VerificationText = $"&Open {Product.Name} now",
            VerificationChecked = true,
            Width = 240,
        });

        if (done.VerificationChecked)
        {
            Launch(result.Directory);
        }

        return ExitCodes.Success;
    }

    private static void Launch(string directory)
    {
        try
        {
            var exe = Path.Combine(directory, Product.AppExeName);
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = directory })?.Dispose();
            SetupLog.Write("Launched the app.");
        }
        catch (Exception ex)
        {
            SetupLog.Write("Could not launch the app", ex);
        }
    }
}
