namespace NexusExplorer.Setup.Core;

/// <summary>Progress shown in the setup window.</summary>
/// <param name="Fraction">0 to 1.</param>
/// <param name="Status">First line, for example "Copying files... 42%".</param>
/// <param name="Detail">Second line, for example the current file name.</param>
/// <param name="CanCancel">False once the step that swaps folders has started.</param>
internal readonly record struct SetupProgress(double Fraction, string Status, string Detail, bool CanCancel);

/// <summary>
/// Keeps only the latest progress value. The UI reads it on a timer, so the worker thread never waits for the UI.
/// </summary>
internal sealed class LatestProgress : IProgress<SetupProgress>
{
    private readonly object _gate = new();
    private SetupProgress _value = new(0, "Preparing...", " ", true);

    public SetupProgress Value
    {
        get { lock (_gate) return _value; }
    }

    public void Report(SetupProgress value)
    {
        lock (_gate) _value = value;
    }
}

internal static class Format
{
    public static string Size(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} bytes" : $"{value:0.#} {units[unit]}";
    }

    /// <summary>Shortens long text in the middle so the setup window keeps one line per field.</summary>
    public static string Middle(string text, int max = 64)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var keep = (max - 3) / 2;
        return string.Concat(text.AsSpan(0, keep), "...", text.AsSpan(text.Length - keep));
    }
}
