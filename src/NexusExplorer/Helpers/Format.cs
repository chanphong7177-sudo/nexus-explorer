using System.Globalization;

namespace NexusExplorer.Helpers;

/// <summary>Human-readable formatting for sizes, dates and counts.</summary>
public static class Format
{
    private static readonly string[] Units = ["bytes", "KB", "MB", "GB", "TB", "PB"];

    public static string Bytes(long? bytes)
    {
        if (bytes is null)
        {
            return string.Empty;
        }

        double value = bytes.Value;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes.Value:N0} {(bytes.Value == 1 ? "byte" : "bytes")}"
            : value.ToString(value >= 100 ? "0" : value >= 10 ? "0.#" : "0.##", CultureInfo.CurrentCulture) + " " + Units[unit];
    }

    public static string Date(DateTimeOffset? value) =>
        value is null ? string.Empty : value.Value.LocalDateTime.ToString("MMM d, yyyy  HH:mm", CultureInfo.CurrentCulture);

    public static string LongDate(DateTimeOffset? value) =>
        value is null ? string.Empty : value.Value.LocalDateTime.ToString("dddd, MMMM d, yyyy 'at' HH:mm", CultureInfo.CurrentCulture);

    public static string Relative(DateTimeOffset? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        var delta = DateTimeOffset.Now - value.Value;
        return delta.TotalSeconds switch
        {
            < 60 => "Just now",
            < 3600 => $"{(int)delta.TotalMinutes} min ago",
            < 86400 => $"{(int)delta.TotalHours} h ago",
            < 86400 * 2 => "Yesterday",
            < 86400 * 7 => $"{(int)delta.TotalDays} days ago",
            _ => Date(value),
        };
    }

    /// <summary>Rough length of time for "not used for …": "3 years", "14 months", "45 days".</summary>
    public static string Age(TimeSpan span)
    {
        var days = (int)Math.Max(0, span.TotalDays);
        return days switch
        {
            >= 730 => Count(days / 365, "year"),
            >= 60 => Count(days / 30, "month"),
            _ => Count(days, "day"),
        };
    }

    /// <summary>Time left, rounded the way people say it: "less than a minute", "about 4 min", "about 2 h 10 min".</summary>
    public static string TimeLeft(TimeSpan span) => span.TotalSeconds switch
    {
        < 50 => "less than a minute left",
        < 3600 => $"about {Math.Max(1, (int)Math.Round(span.TotalMinutes))} min left",
        _ => $"about {(int)span.TotalHours} h {span.Minutes} min left",
    };

    public static string Count(int count, string singular, string? plural = null) =>
        $"{count:N0} {(count == 1 ? singular : plural ?? singular + "s")}";
}
