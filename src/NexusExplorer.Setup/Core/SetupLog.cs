using System.Text;

namespace NexusExplorer.Setup.Core;

/// <summary>
/// Plain text log, appended to %TEMP%\NexusExplorer-Setup.log unless /log= says otherwise.
/// Logging never throws: a setup must not fail because its log could not be written.
/// </summary>
internal static class SetupLog
{
    private static readonly object Gate = new();
    private static string _path = Path.Combine(Path.GetTempPath(), "NexusExplorer-Setup.log");

    public static string FilePath => _path;

    public static void Initialize(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _path = path;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Keep the log from growing forever across many runs.
            var info = new FileInfo(_path);
            if (info.Exists && info.Length > 2 * 1024 * 1024)
            {
                info.Delete();
            }
        }
        catch
        {
            // Ignore. Write() will fail quietly too.
        }
    }

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}";
        lock (Gate)
        {
            try
            {
                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch
            {
                // Ignore.
            }
        }
    }

    public static void Write(string message, Exception ex) => Write($"{message}: {ex}");
}
