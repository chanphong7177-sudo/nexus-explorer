using NexusExplorer.Setup.Core;
using NexusExplorer.Setup.Ui;

namespace NexusExplorer.Setup;

/// <summary>
/// Entry point. With an embedded payload this exe is Setup.exe; without one (or with /uninstall) it is the
/// uninstaller. See <see cref="SetupOptions"/> for the command line.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        SetupOptions options;
        try
        {
            options = SetupOptions.Parse(args);
        }
        catch (SetupUsageException ex)
        {
            SetupLog.Write(ex.Message);
            if (!args.Any(a => a.Trim().TrimStart('/', '-').Equals("quiet", StringComparison.OrdinalIgnoreCase)))
            {
                Dialogs.ShowMessage(DialogIcon.Warning, ex.Message, SetupOptions.UsageText);
            }

            return ExitCodes.BadArguments;
        }

        SetupLog.Initialize(options.LogPath);
        SetupLog.Write($"{Product.Name} Setup {Product.Version} started: {string.Join(' ', args)}");

        try
        {
            if (options.ShowHelp)
            {
                Dialogs.ShowMessage(DialogIcon.Information, $"{Product.Name} Setup {Product.Version}", SetupOptions.UsageText);
                return ExitCodes.Success;
            }

            if (options.WaitForProcessId is { } pid)
            {
                WaitForExit(pid);
            }

            var code = options.Uninstall || !Payload.IsPresent
                ? UninstallFlow.Run(options)
                : InstallFlow.Run(options);
            SetupLog.Write($"Exit code {code}");
            return code;
        }
        catch (Exception ex)
        {
            SetupLog.Write("Unexpected error", ex);
            if (!options.Quiet)
            {
                Dialogs.ShowMessage(DialogIcon.Error, "Setup stopped because of an error", ex.Message,
                    $"{ex}\n\nLog: {SetupLog.FilePath}");
            }

            return ExitCodes.Failed;
        }
    }

    /// <summary>
    /// Waits up to a minute for the process that started us (the app, when it updates itself), plus a short
    /// grace period: a process that is shutting down can still hold its exe and DLLs open for a moment.
    /// </summary>
    private static void WaitForExit(int processId)
    {
        static bool IsAlive(int id)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(id);
                return !process.HasExited;
            }
            catch (Exception)
            {
                // Not found, or exiting and no longer queryable: check the process list itself.
                return System.Diagnostics.Process.GetProcesses().Any(p =>
                {
                    using (p)
                    {
                        return p.Id == id;
                    }
                });
            }
        }

        SetupLog.Write($"Waiting for process {processId} to exit...");
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (IsAlive(processId) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(250);
        }

        SetupLog.Write(IsAlive(processId)
            ? $"Process {processId} is still running after a minute. Carrying on; the running-app check decides."
            : $"Process {processId} has exited.");
        Thread.Sleep(750);
    }
}
