using NexusExplorer.Setup.Core;
using NexusExplorer.Setup.Ui;
using static NexusExplorer.Setup.Native.TaskDialogInterop;

namespace NexusExplorer.Setup;

/// <summary>The uninstall path through the program: windows in normal mode, none with /quiet.</summary>
internal static class UninstallFlow
{
    private const int UninstallButton = Dialogs.FirstCustomButtonId;
    private const int RetryButton = Dialogs.FirstCustomButtonId + 1;

    public static int Run(SetupOptions options)
    {
        var directory = Uninstaller.FindInstallDirectory(options);
        if (directory is null)
        {
            SetupLog.Write("Nothing to uninstall: no install entry and no app folder found.");
            if (!options.Quiet)
            {
                Dialogs.ShowMessage(DialogIcon.Information, $"{Product.Name} is not installed",
                    "There is nothing to remove for your Windows account.");
            }

            // Clean up stray shortcuts and the registry entry anyway. Both are harmless to remove.
            InstalledProduct.Delete();
            return ExitCodes.Success;
        }

        if (Uninstaller.MustRelocate(options, directory))
        {
            using var copy = Uninstaller.Relocate(options, directory);
            if (!options.Quiet)
            {
                return ExitCodes.Success; // The copy shows the windows from here on.
            }

            // Quiet callers (scripts, winget) expect the uninstall to be done when we exit.
            copy.WaitForExit();
            return copy.ExitCode;
        }

        try
        {
            return options.Quiet ? RunQuiet(options, directory) : RunInteractive(directory);
        }
        finally
        {
            if (options.Relocated)
            {
                // Only clear the leftover Uninstall.exe when the app itself is gone. If the uninstall stopped early
                // (app open, cancelled, error) the install must stay complete, uninstaller included.
                var appGone = !File.Exists(Path.Combine(directory, Product.AppExeName));
                Uninstaller.ScheduleCleanup(appGone && Directory.Exists(directory) ? directory : null);
            }
        }
    }

    private static int RunQuiet(SetupOptions options, string directory)
    {
        try
        {
            var result = Uninstaller.Uninstall(directory, options.Purge, new LatestProgress(), CancellationToken.None);
            return RealFailures(result).Count == 0 ? ExitCodes.Success : ExitCodes.Failed;
        }
        catch (AppRunningException ex)
        {
            SetupLog.Write(ex.Message);
            return ExitCodes.AppRunning;
        }
        catch (Exception ex)
        {
            SetupLog.Write("Uninstall failed", ex);
            return ExitCodes.Failed;
        }
    }

    private static int RunInteractive(string directory)
    {
        var confirm = Dialogs.Show(new DialogPage
        {
            Title = $"Uninstall {Product.Name}",
            Icon = DialogIcon.App,
            Instruction = $"Remove {Product.Name}?",
            Content =
                "This removes the app, its Start menu and desktop shortcuts, and its entry in Settings > Apps.\n\n" +
                $"Folder:  {directory}\n\n" +
                "Your files are not touched.",
            Buttons = [new DialogButton(UninstallButton, "&Uninstall")],
            CommonButtons = CommonButtons.Cancel,
            DefaultButton = CommonButtonsDefault,
            VerificationText = "Also delete my settings, favorites and history",
            VerificationChecked = false,
            Width = 280,
        });

        if (confirm.Button != UninstallButton)
        {
            SetupLog.Write("Uninstall cancelled.");
            return ExitCodes.Cancelled;
        }

        var purge = confirm.VerificationChecked;
        while (true)
        {
            UninstallResult? result = null;
            var outcome = Dialogs.RunWithProgress(
                new DialogPage
                {
                    Title = $"Uninstall {Product.Name}",
                    Instruction = $"Removing {Product.Name}...",
                    Content = "Preparing...\n ",
                    CommonButtons = CommonButtons.Cancel,
                    Width = 280,
                },
                (progress, token) => result = Uninstaller.Uninstall(directory, purge, progress, token));

            if (outcome.Cancelled)
            {
                return ExitCodes.Cancelled;
            }

            if (outcome.Error is AppRunningException running)
            {
                var retry = Dialogs.Show(new DialogPage
                {
                    Title = $"Uninstall {Product.Name}",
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
                SetupLog.Write("Uninstall failed", outcome.Error);
                Dialogs.ShowMessage(DialogIcon.Error, "Uninstall could not finish",
                    outcome.Error is SetupException ? outcome.Error.Message : "Something went wrong while removing the app.",
                    $"{outcome.Error.GetType().Name}: {outcome.Error.Message}\n\nLog: {SetupLog.FilePath}");
                return ExitCodes.Failed;
            }

            var failures = RealFailures(result!);
            if (failures.Count > 0)
            {
                Dialogs.ShowMessage(DialogIcon.Warning, $"{Product.Name} was mostly removed",
                    $"{failures.Count} file(s) could not be deleted, probably because they are open. " +
                    "Restart Windows, then delete this folder by hand:\n\n" + directory,
                    string.Join("\n", failures.Take(20)) + (failures.Count > 20 ? "\n..." : ""));
                return ExitCodes.Failed;
            }

            Dialogs.ShowMessage(DialogIcon.App, $"{Product.Name} was removed",
                purge
                    ? "The app and your settings, favorites and history were deleted."
                    : "Your settings, favorites and history were kept, in case you install it again.");
            return ExitCodes.Success;
        }
    }

    // The original Uninstall.exe may still be held by the process that started this copy.
    // ScheduleCleanup deletes it a moment later, so it is not a real failure.
    private static List<string> RealFailures(UninstallResult result) =>
        result.Failed
            .Where(path => !string.Equals(Path.GetFileName(path), Product.UninstallerExeName, StringComparison.OrdinalIgnoreCase)
                           || !SafePaths.SamePath(Path.GetDirectoryName(path)!, result.Directory))
            .ToList();

    // Make Cancel the default button on the uninstall confirmation, so Enter does not remove the app by accident.
    private const int CommonButtonsDefault = IDCANCEL;
}
