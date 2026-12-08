namespace NexusExplorer.Services.Search;

/// <summary>
/// Where a search looks: one or more folders (each with its subfolders), or every indexed location.
/// Encoded as text for history, saved searches and tab keys: <c>index</c>, or folder paths joined by <c>|</c>.
/// </summary>
public sealed record SearchScope
{
    public const string IndexToken = "index";

    private SearchScope(IReadOnlyList<string> folders, bool allIndexed)
    {
        Folders = folders;
        AllIndexed = allIndexed;
    }

    public IReadOnlyList<string> Folders { get; }

    /// <summary>True for "all indexed locations".</summary>
    public bool AllIndexed { get; }

    public static SearchScope Indexed { get; } = new([], true);

    public static SearchScope ForFolders(IEnumerable<string> folders)
    {
        var list = new List<string>();
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            {
                continue;
            }

            var normalized = Normalize(folder);
            // Drop folders already inside another chosen folder, so nothing is searched twice.
            if (list.Any(existing => IsSameOrInside(normalized, existing)))
            {
                continue;
            }

            list.RemoveAll(existing => IsSameOrInside(existing, normalized));
            list.Add(normalized);
        }

        return new SearchScope(list, false);
    }

    public static SearchScope ForFolder(string folder) => ForFolders([folder]);

    public bool IsEmpty => !AllIndexed && Folders.Count == 0;

    public string Encode() => AllIndexed ? IndexToken : string.Join('|', Folders);

    public static SearchScope Decode(string? text) =>
        string.Equals(text, IndexToken, StringComparison.OrdinalIgnoreCase)
            ? Indexed
            : ForFolders((text ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Short label such as "Projects", "Projects + 2 more" or "All indexed locations".</summary>
    public string Describe()
    {
        if (AllIndexed)
        {
            return "All indexed locations";
        }

        if (Folders.Count == 0)
        {
            return "Nowhere";
        }

        var first = DisplayName(Folders[0]);
        return Folders.Count == 1 ? first : $"{first} + {Folders.Count - 1} more";
    }

    public static string DisplayName(string folder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(folder);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? folder : name;
    }

    /// <summary>Full path without a trailing separator, except for drive roots ("D:\").</summary>
    public static string Normalize(string folder)
    {
        var full = Path.GetFullPath(folder);
        var root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase) ? full : Path.TrimEndingDirectorySeparator(full);
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or somewhere below it.</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        var a = Path.TrimEndingDirectorySeparator(path);
        var b = Path.TrimEndingDirectorySeparator(folder);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return a.Length > b.Length && a.StartsWith(b, StringComparison.OrdinalIgnoreCase)
            && (b.EndsWith(Path.DirectorySeparatorChar) || a[b.Length] == Path.DirectorySeparatorChar);
    }
}
