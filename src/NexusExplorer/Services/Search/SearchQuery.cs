using System.Globalization;
using System.Text.RegularExpressions;

namespace NexusExplorer.Services.Search;

/// <summary>
/// A parsed search. Plain words must all appear in the name (case-insensitive, <c>*</c> and <c>?</c>
/// wildcards allowed, "quoted phrases" kept together). Filters narrow the results:
/// <list type="bullet">
/// <item><c>ext:pdf</c> or <c>*.pdf</c>: extension (several: <c>ext:jpg,png</c>)</item>
/// <item><c>kind:image</c>: folder, file, image, video, audio, document, spreadsheet, presentation, pdf, archive, code, text, app</item>
/// <item><c>size:&gt;10MB</c>, <c>size:&lt;500KB</c>, <c>size:1MB..1GB</c>, <c>size:empty</c></item>
/// <item><c>modified:today</c>, <c>yesterday</c>, <c>week</c>, <c>month</c>, <c>year</c>, <c>&gt;2025-01-31</c>, <c>&lt;2024-06-01</c>, <c>2025-01-01..2025-03-31</c></item>
/// <item><c>content:"some text"</c>: text inside text and source files (up to 4 MB each)</item>
/// </list>
/// </summary>
public sealed class SearchQuery
{
    private SearchQuery()
    {
    }

    public string Text { get; private init; } = string.Empty;
    public IReadOnlyList<Regex> NamePatterns { get; private init; } = [];
    public IReadOnlySet<string> Extensions { get; private init; } = new HashSet<string>();
    public IReadOnlySet<FileCategory> Categories { get; private init; } = new HashSet<FileCategory>();
    public bool? FoldersOnly { get; private init; }
    public long? MinSize { get; private init; }
    public long? MaxSize { get; private init; }
    public DateTime? ModifiedAfter { get; private init; }
    public DateTime? ModifiedBefore { get; private init; }
    public string? Content { get; private init; }

    /// <summary>Problems found while parsing (unknown kinds, bad sizes). Shown to the user; the rest still runs.</summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>True when the query has nothing to match on.</summary>
    public bool IsEmpty => NamePatterns.Count == 0 && Extensions.Count == 0 && Categories.Count == 0 && FoldersOnly is null
        && MinSize is null && MaxSize is null && ModifiedAfter is null && ModifiedBefore is null && Content is null;

    /// <summary>Filters that need file data (size, content) cannot match folders.</summary>
    public bool FilesOnly => FoldersOnly == false || Extensions.Count > 0 || Content is not null || MinSize is not null || MaxSize is not null
        || Categories.Any(c => c != FileCategory.Folder);

    public static SearchQuery Parse(string text, DateTime? now = null)
    {
        var today = (now ?? DateTime.Now).Date;
        var patterns = new List<Regex>();
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new HashSet<FileCategory>();
        var warnings = new List<string>();
        bool? foldersOnly = null;
        long? minSize = null, maxSize = null;
        DateTime? after = null, before = null;
        string? content = null;

        foreach (var token in Tokenize(text))
        {
            var colon = token.IndexOf(':');
            var key = colon > 0 ? token[..colon].ToLowerInvariant() : string.Empty;
            var value = colon > 0 ? token[(colon + 1)..].Trim('"') : token;

            switch (key)
            {
                case "ext" or "type":
                    foreach (var e in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        extensions.Add(e.StartsWith('.') ? e : "." + e);
                    }

                    break;

                case "kind":
                    foreach (var k in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        switch (k.ToLowerInvariant())
                        {
                            case "folder" or "folders" or "dir": foldersOnly = true; break;
                            case "file" or "files": foldersOnly = false; break;
                            case "image" or "images" or "photo" or "picture": categories.Add(FileCategory.Image); break;
                            case "video" or "videos" or "movie": categories.Add(FileCategory.Video); break;
                            case "audio" or "music" or "song": categories.Add(FileCategory.Audio); break;
                            case "document" or "doc" or "docs": categories.Add(FileCategory.Document); break;
                            case "spreadsheet" or "sheet" or "excel": categories.Add(FileCategory.Spreadsheet); break;
                            case "presentation" or "slides": categories.Add(FileCategory.Presentation); break;
                            case "pdf": categories.Add(FileCategory.Pdf); break;
                            case "archive" or "zip": categories.Add(FileCategory.Archive); break;
                            case "code" or "source": categories.Add(FileCategory.Code); break;
                            case "text" or "txt": categories.Add(FileCategory.Text); break;
                            case "app" or "program" or "exe": categories.Add(FileCategory.Executable); break;
                            default: warnings.Add($"Unknown kind “{k}”."); break;
                        }
                    }

                    break;

                case "size":
                    if (!TryParseRange(value, TryParseSize, out var lo, out var hi))
                    {
                        warnings.Add($"Can't read size “{value}”. Try size:>10MB or size:1MB..5MB.");
                    }
                    else
                    {
                        minSize = lo;
                        maxSize = hi;
                    }

                    break;

                case "modified" or "date" or "changed":
                    if (!TryParseDateFilter(value, today, out var from, out var to))
                    {
                        warnings.Add($"Can't read date “{value}”. Try modified:week or modified:>2025-01-31.");
                    }
                    else
                    {
                        after = from;
                        before = to;
                    }

                    break;

                case "content" or "contains" or "text":
                    if (value.Length > 0)
                    {
                        content = value;
                    }

                    break;

                default:
                    // "*.pdf" alone means an extension filter, like Explorer.
                    if (token.StartsWith("*.", StringComparison.Ordinal) && token.IndexOfAny(['*', '?'], 2) < 0)
                    {
                        extensions.Add(token[1..]);
                    }
                    else if (token.Length > 0)
                    {
                        patterns.Add(ToRegex(token.Trim('"')));
                    }

                    break;
            }
        }

        return new SearchQuery
        {
            Text = text.Trim(),
            NamePatterns = patterns,
            Extensions = extensions,
            Categories = categories,
            FoldersOnly = foldersOnly,
            MinSize = minSize,
            MaxSize = maxSize,
            ModifiedAfter = after,
            ModifiedBefore = before,
            Content = content,
            Warnings = warnings,
        };
    }

    /// <summary>Name-level test (everything except content). <paramref name="size"/> is null for folders.</summary>
    public bool MatchesEntry(ReadOnlySpan<char> name, bool isFolder, long? size, DateTime lastWriteLocal)
    {
        if (isFolder ? FilesOnly : FoldersOnly == true)
        {
            return false;
        }

        if (Extensions.Count > 0 || Categories.Count > 0)
        {
            var extension = Path.GetExtension(name).ToString();
            if (Extensions.Count > 0 && !Extensions.Contains(extension))
            {
                return false;
            }

            if (Categories.Count > 0 && !Categories.Contains(FileTypeRegistry.Describe(extension).Category))
            {
                return false;
            }
        }

        if (MinSize is { } min && size < min || MaxSize is { } max && size > max)
        {
            return false;
        }

        if (ModifiedAfter is { } after && lastWriteLocal < after || ModifiedBefore is { } before && lastWriteLocal >= before)
        {
            return false;
        }

        if (NamePatterns.Count > 0)
        {
            var nameText = name.ToString();
            foreach (var pattern in NamePatterns)
            {
                if (!pattern.IsMatch(nameText))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // ----- Parsing helpers ------------------------------------------------------------------------

    private static IEnumerable<string> Tokenize(string text)
    {
        // Splits on spaces, keeping "quoted phrases" (also after a key, as in content:"two words").
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                current.Append(c);
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    /// <summary>Plain text matches anywhere in the name; * and ? are wildcards.</summary>
    private static Regex ToRegex(string text)
    {
        var hasWildcard = text.IndexOfAny(['*', '?']) >= 0;
        var escaped = Regex.Escape(text).Replace(@"\*", ".*").Replace(@"\?", ".");
        var pattern = hasWildcard ? $"^{escaped}$" : escaped;
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    }

    private delegate bool ValueParser<T>(string text, out T value);

    /// <summary>Reads "&gt;x", "&gt;=x", "&lt;x", "x..y" or "x" (exact, for sizes means "about").</summary>
    private static bool TryParseRange(string text, ValueParser<long> parse, out long? min, out long? max)
    {
        min = max = null;
        text = text.Trim();
        if (text.Equals("empty", StringComparison.OrdinalIgnoreCase))
        {
            min = max = 0;
            return true;
        }

        if (text.Contains(".."))
        {
            var parts = text.Split("..");
            if (parts.Length == 2 && parse(parts[0], out var a) && parse(parts[1], out var b))
            {
                min = Math.Min(a, b);
                max = Math.Max(a, b);
                return true;
            }

            return false;
        }

        if (text.StartsWith(">=", StringComparison.Ordinal) && parse(text[2..], out var ge)) { min = ge; return true; }
        if (text.StartsWith("<=", StringComparison.Ordinal) && parse(text[2..], out var le)) { max = le; return true; }
        if (text.StartsWith('>') && parse(text[1..], out var gt)) { min = gt + 1; return true; }
        if (text.StartsWith('<') && parse(text[1..], out var lt)) { max = lt - 1; return true; }
        if (parse(text, out var exact))
        {
            // "size:10MB" means roughly 10 MB: within 10% either way.
            min = (long)(exact * 0.9);
            max = (long)(exact * 1.1);
            return true;
        }

        return false;
    }

    private static bool TryParseSize(string text, out long bytes)
    {
        bytes = 0;
        var match = Regex.Match(text.Trim(), @"^(?<n>\d+(?:[.,]\d+)?)\s*(?<u>b|kb|k|mb|m|gb|g|tb|t)?$", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            return false;
        }

        var number = double.Parse(match.Groups["n"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var multiplier = match.Groups["u"].Value.ToLowerInvariant() switch
        {
            "kb" or "k" => 1024d,
            "mb" or "m" => 1024d * 1024,
            "gb" or "g" => 1024d * 1024 * 1024,
            "tb" or "t" => 1024d * 1024 * 1024 * 1024,
            _ => 1d,
        };
        bytes = (long)(number * multiplier);
        return true;
    }

    private static bool TryParseDateFilter(string text, DateTime today, out DateTime? after, out DateTime? before)
    {
        after = before = null;
        switch (text.ToLowerInvariant())
        {
            case "today": after = today; return true;
            case "yesterday": after = today.AddDays(-1); before = today; return true;
            case "week" or "thisweek" or "7d": after = today.AddDays(-7); return true;
            case "month" or "thismonth" or "30d": after = today.AddDays(-30); return true;
            case "year" or "thisyear" or "365d": after = today.AddDays(-365); return true;
        }

        static bool ParseDate(string s, out DateTime date)
        {
            var ok = DateTime.TryParse(s.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out date)
                || DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out date);
            date = date.Date;
            return ok;
        }

        DateTime d;
        if (text.Contains(".."))
        {
            // from..to, both days included
            var parts = text.Split("..");
            if (parts.Length != 2 || !ParseDate(parts[0], out var a) || !ParseDate(parts[1], out var b))
            {
                return false;
            }

            after = a < b ? a : b;
            before = (a < b ? b : a).AddDays(1);
            return true;
        }

        if (text.StartsWith(">=", StringComparison.Ordinal) && ParseDate(text[2..], out d)) { after = d; return true; }
        if (text.StartsWith("<=", StringComparison.Ordinal) && ParseDate(text[2..], out d)) { before = d.AddDays(1); return true; }
        if (text.StartsWith('>') && ParseDate(text[1..], out d)) { after = d.AddDays(1); return true; }
        if (text.StartsWith('<') && ParseDate(text[1..], out d)) { before = d; return true; }
        if (ParseDate(text, out d)) { after = d; before = d.AddDays(1); return true; }
        return false;
    }
}
