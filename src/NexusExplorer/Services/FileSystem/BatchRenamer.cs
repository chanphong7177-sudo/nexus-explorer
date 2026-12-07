using System.Globalization;
using System.Text.RegularExpressions;

namespace NexusExplorer.Services.FileSystem;

public enum NameCase
{
    Unchanged,
    Lower,
    Upper,
    Title,
}

/// <summary>
/// How to build the new names. Steps run in this order on the name without its extension
/// (or with it, when <see cref="IncludeExtension"/> is set): find/replace, then case, then the
/// <see cref="Pattern"/>, where <c>{name}</c> is the result so far.
/// </summary>
public sealed record BatchRenameOptions
{
    /// <summary>
    /// Template for the new name. Tokens: <c>{name}</c>, <c>{n}</c> or <c>{n:000}</c> (counter,
    /// zero-padded to the number of zeros), <c>{date}</c> or <c>{date:yyyy-MM-dd}</c> (date modified),
    /// <c>{ext}</c> (extension without the dot), <c>{parent}</c> (containing folder name).
    /// </summary>
    public string Pattern { get; init; } = "{name}";
    public string Find { get; init; } = string.Empty;
    public string Replace { get; init; } = string.Empty;
    public bool UseRegex { get; init; }
    public bool MatchCase { get; init; }
    public NameCase Case { get; init; } = NameCase.Unchanged;
    public int Start { get; init; } = 1;
    public int Step { get; init; } = 1;

    /// <summary>When false (the default) the extension is kept as it is and only the base name changes.</summary>
    public bool IncludeExtension { get; init; }
}

/// <summary>One line of the preview. <see cref="Error"/> is set when the new name cannot be used.</summary>
public sealed record RenamePlanItem(string Path, string OldName, string NewName, string? Error)
{
    public bool Changes => Error is null && !string.Equals(OldName, NewName, StringComparison.Ordinal);
}

public sealed record BatchRenameResult(int Renamed, string? Error, bool RolledBack);

/// <summary>Plans and applies a rename of many files at once, all or nothing.</summary>
public static partial class BatchRenamer
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    [GeneratedRegex(@"\{(name|n|date|ext|parent)(?::([^}]*))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();

    /// <summary>
    /// Builds the new name of every path (in the given order, which drives <c>{n}</c>) and checks
    /// each one: invalid characters, reserved names, two items getting the same name, or a name
    /// already taken by a file that is not part of the rename.
    /// </summary>
    public static IReadOnlyList<RenamePlanItem> Plan(IReadOnlyList<string> paths, BatchRenameOptions options)
    {
        Regex? find = null;
        string? patternError = null;
        if (options.Find.Length > 0)
        {
            try
            {
                var regexOptions = options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
                find = new Regex(options.UseRegex ? options.Find : Regex.Escape(options.Find), regexOptions, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex)
            {
                patternError = $"The find pattern is not a valid regular expression: {ex.Message}";
            }
        }

        var items = new List<RenamePlanItem>(paths.Count);
        for (var i = 0; i < paths.Count; i++)
        {
            var path = Path.TrimEndingDirectorySeparator(paths[i]);
            var oldName = Path.GetFileName(path);
            if (patternError is not null)
            {
                items.Add(new(path, oldName, oldName, patternError));
                continue;
            }

            var isFolder = Directory.Exists(path);
            var keepExtension = !options.IncludeExtension && !isFolder;
            var extension = keepExtension ? Path.GetExtension(oldName) : string.Empty;
            var stem = keepExtension ? Path.GetFileNameWithoutExtension(oldName) : oldName;

            string newName;
            try
            {
                if (find is not null)
                {
                    stem = find.Replace(stem, options.UseRegex ? options.Replace : options.Replace.Replace("$", "$$"));
                }

                stem = ApplyCase(stem, options.Case);
                var number = options.Start + (i * options.Step);
                var modified = File.GetLastWriteTime(path);
                var parent = Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty;
                var ext = Path.GetExtension(oldName).TrimStart('.');
                stem = TokenRegex().Replace(string.IsNullOrEmpty(options.Pattern) ? "{name}" : options.Pattern, m =>
                {
                    var format = m.Groups[2].Success ? m.Groups[2].Value : null;
                    return m.Groups[1].Value.ToLowerInvariant() switch
                    {
                        "name" => stem,
                        "n" => format is { Length: > 0 } && format.All(c => c == '0')
                            ? number.ToString(new string('0', format.Length), CultureInfo.InvariantCulture)
                            : number.ToString(format, CultureInfo.InvariantCulture),
                        "date" => modified.ToString(string.IsNullOrEmpty(format) ? "yyyy-MM-dd" : format, CultureInfo.InvariantCulture),
                        "ext" => ext,
                        "parent" => parent,
                        _ => m.Value,
                    };
                });
                newName = stem + extension;
            }
            catch (Exception ex) when (ex is FormatException or RegexMatchTimeoutException)
            {
                items.Add(new(path, oldName, oldName, $"Couldn’t build the name: {ex.Message}"));
                continue;
            }

            items.Add(new(path, oldName, newName, ValidateName(newName)));
        }

        return CheckCollisions(items);
    }

    private static string ApplyCase(string value, NameCase mode) => mode switch
    {
        NameCase.Lower => value.ToLower(CultureInfo.CurrentCulture),
        NameCase.Upper => value.ToUpper(CultureInfo.CurrentCulture),
        NameCase.Title => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.ToLower(CultureInfo.CurrentCulture)),
        _ => value,
    };

    public static string? ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "The name is empty.";
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return "Names can’t contain \\ / : * ? \" < > |";
        }

        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return "Names can’t end with a dot or a space.";
        }

        if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(name)))
        {
            return $"“{name}” is reserved by Windows.";
        }

        return name.Length > 255 ? "The name is longer than 255 characters." : null;
    }

    private static IReadOnlyList<RenamePlanItem> CheckCollisions(List<RenamePlanItem> items)
    {
        // Names that will exist in each folder once the rename is done, from the items themselves.
        var targets = items
            .Where(i => i.Error is null)
            .GroupBy(i => Path.Combine(Path.GetDirectoryName(i.Path)!, i.NewName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Error is not null || string.Equals(item.OldName, item.NewName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Path.Combine(Path.GetDirectoryName(item.Path)!, item.NewName);
            if (targets.TryGetValue(target, out var count) && count > 1)
            {
                items[i] = item with { Error = "Another item gets the same name." };
            }
            else if (!sources.Contains(target) && (File.Exists(target) || Directory.Exists(target)))
            {
                items[i] = item with { Error = "An item with this name already exists." };
            }
        }

        return items;
    }

    /// <summary>
    /// Renames every item that changes. Items are first moved to unique temporary names and then to
    /// their final names, so swaps and chains (a→b, b→c) work. If any step fails, everything done so
    /// far is moved back.
    /// </summary>
    public static Task<BatchRenameResult> ApplyAsync(IReadOnlyList<RenamePlanItem> plan, IAppLogger log) => Task.Run(() =>
    {
        if (plan.FirstOrDefault(p => p.Error is not null) is { } bad)
        {
            return new BatchRenameResult(0, $"“{bad.OldName}”: {bad.Error}", false);
        }

        var work = plan.Where(p => p.Changes).ToList();
        var token = Guid.NewGuid().ToString("N")[..8];

        // (current path, original path) for every completed move, for rollback.
        var done = new List<(string Current, string Original)>();
        try
        {
            var staged = new List<(RenamePlanItem Item, string Temp)>();
            for (var i = 0; i < work.Count; i++)
            {
                var item = work[i];
                var temp = Path.Combine(Path.GetDirectoryName(item.Path)!, $"~nexus-rename-{token}-{i}");
                Move(item.Path, temp);
                done.Add((temp, item.Path));
                staged.Add((item, temp));
            }

            foreach (var (item, temp) in staged)
            {
                var final = Path.Combine(Path.GetDirectoryName(item.Path)!, item.NewName);
                Move(temp, final);
                var index = done.FindIndex(d => string.Equals(d.Current, temp, StringComparison.OrdinalIgnoreCase));
                done[index] = (final, item.Path);
            }

            log.Info($"Batch rename: {work.Count} item(s) renamed.");
            return new BatchRenameResult(work.Count, null, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("Batch rename failed; rolling back.", ex);
            var rollbackFailed = false;
            for (var i = done.Count - 1; i >= 0; i--)
            {
                try
                {
                    Move(done[i].Current, done[i].Original);
                }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    rollbackFailed = true;
                    log.Error($"Rollback could not restore {done[i].Original} (now {done[i].Current}).", rollbackError);
                }
            }

            var message = rollbackFailed
                ? $"{ex.Message} Some items could not be restored; look for names starting with “~nexus-rename-” and see the log."
                : $"{ex.Message} Nothing was renamed.";
            return new BatchRenameResult(0, message, !rollbackFailed);
        }
    });

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to);
        }
    }
}
