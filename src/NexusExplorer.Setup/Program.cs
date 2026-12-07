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
}
