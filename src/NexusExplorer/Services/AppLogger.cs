using System.Text;

namespace NexusExplorer.Services;

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message, Exception? exception = null);
    void Error(string message, Exception? exception = null);
}

/// <summary>Minimal thread-safe file logger: one file per day in %LocalAppData%\NexusExplorer\logs.</summary>
public sealed class FileAppLogger : IAppLogger
{
    private readonly object _gate = new();

    public void Info(string message) => Write("INFO", message, null);
    public void Warn(string message, Exception? exception = null) => Write("WARN", message, exception);
    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var line = new StringBuilder()
            .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
            .Append(" [").Append(level).Append("] ")
            .Append(message);
        if (exception is not null)
        {
            line.AppendLine().Append(exception);
        }

        System.Diagnostics.Debug.WriteLine(line.ToString());
        try
        {
            lock (_gate)
            {
                AppPaths.EnsureCreated();
                var file = Path.Combine(AppPaths.LogDirectory, $"nexus-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(file, line.AppendLine().ToString());
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
