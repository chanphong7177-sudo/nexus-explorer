namespace NexusExplorer.Tests.Support;

/// <summary>
/// A fresh folder under %TEMP%\NexusExplorerTests for one test, deleted afterwards. Tests only ever
/// create, change and delete files inside it.
/// </summary>
public sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NexusExplorerTests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    /// <summary>Writes a text file (creating folders) and returns its full path.</summary>
    public string File(string relative, string content = "", DateTime? modified = null)
    {
        var full = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        if (modified is { } when)
        {
            System.IO.File.SetLastWriteTime(full, when);
        }

        return full;
    }

    /// <summary>Writes a file of <paramref name="size"/> bytes.</summary>
    public string Sized(string relative, long size)
    {
        var full = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        using var stream = new FileStream(full, FileMode.Create);
        stream.SetLength(size);
        return full;
    }

    public string Folder(string relative)
    {
        var full = Combine(relative);
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                {
                    System.IO.File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // A test left a handle open; %TEMP% cleanup takes care of it later.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Logger that keeps messages in memory.</summary>
public sealed class TestLogger : IAppLogger
{
    public List<string> Lines { get; } = [];

    public void Info(string message) => Add("INFO", message, null);
    public void Warn(string message, Exception? exception = null) => Add("WARN", message, exception);
    public void Error(string message, Exception? exception = null) => Add("ERROR", message, exception);

    private void Add(string level, string message, Exception? exception)
    {
        lock (Lines)
        {
            Lines.Add($"[{level}] {message}{(exception is null ? "" : " " + exception.Message)}");
        }
    }
}

/// <summary>In-memory settings.</summary>
public sealed class TestSettings : ISettingsService
{
    public AppSettings Current { get; } = new();
    public int Saves { get; private set; }
    public void Load()
    {
    }

    public void Save() => Saves++;
}
