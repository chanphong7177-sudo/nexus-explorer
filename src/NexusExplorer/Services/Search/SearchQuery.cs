using System.Globalization;
using System.Text.RegularExpressions;

namespace NexusExplorer.Services.Search;

/// <summary>
/// Everything a query can test about one file system entry without opening the file.
/// Built from a directory listing (live search) or from an index row.
/// </summary>
public readonly ref struct SearchEntry
{
    public SearchEntry(ReadOnlySpan<char> name, ReadOnlySpan<char> parentPath, bool isFolder, long? size,
        DateTime lastWriteLocal, DateTime createdLocal, FileAttributes attributes)
    {
        Name = name;
        ParentPath = parentPath;
        IsFolder = isFolder;
        Size = size;
        LastWriteLocal = lastWriteLocal;
        CreatedLocal = createdLocal;
        Attributes = attributes;
    }

    public ReadOnlySpan<char> Name { get; }
    public ReadOnlySpan<char> ParentPath { get; }
    public bool IsFolder { get; }

    /// <summary>File size; null for folders.</summary>
    public long? Size { get; }

    public DateTime LastWriteLocal { get; }
    public DateTime CreatedLocal { get; }
    public FileAttributes Attributes { get; }
}

/// <summary>
/// A parsed search. Plain words must all appear in the name (case-insensitive, <c>*</c> and <c>?</c>
/// wildcards allowed, "quoted phrases" kept together). Filters narrow the results:
/// <list type="bullet">
/// <item><c>ext:pdf</c> or <c>*.pdf</c>: extension (several: <c>ext:jpg,png</c>)</item>
/// <item><c>kind:image</c>: folder, file, image, video, audio, document, spreadsheet, presentation, pdf, archive, code, text, app</item>
/// <item><c>size:&gt;10MB</c>, <c>size:&lt;500KB</c>, <c>size:1MB..1GB</c>, <c>size:empty</c>, or just <c>&gt;500MB</c></item>
/// <item><c>modified:</c> / <c>created:</c> <c>today</c>, <c>yesterday</c>, <c>week</c> (last 7 days), <c>thisweek</c>,
/// <c>month</c> (last 30 days), <c>thismonth</c>, <c>lastmonth</c>, <c>year</c>, <c>thisyear</c>, <c>lastyear</c>,
/// <c>&gt;2025-01-31</c>, <c>&lt;2024-06-01</c>, <c>2025-01-01..2025-03-31</c></item>
/// <item><c>in:invoices</c>: the containing folder path includes the text</item>
/// <item><c>drive:D</c>: only items on that drive (several: <c>drive:C,D</c>)</item>
/// <item><c>hidden:yes</c> (only hidden), <c>hidden:no</c> (never hidden)</item>
/// <item><c>attr:readonly,archive</c>, <c>attr:-readonly</c> (readonly, hidden, system, archive, compressed, encrypted, offline, link)</item>
/// <item><c>content:"some text"</c>: text inside text, source, PDF, Word, Excel and PowerPoint files</item>
/// </list>
/// A query made only of everyday words, such as <c>PDFs this month</c> or <c>videos &gt;1GB</c>, is read as filters
/// (see <see cref="Interpretation"/>). Put a word in quotes to search for it in names instead.
/// </summary>
public sealed class SearchQuery
{
    private SearchQuery()
    {
    }

    public string Text { get; private init; } = string.Empty;
    public IReadOnlyList<Regex> NamePatterns { get; private init; } = [];

    /// <summary>The plain name words as typed (without wildcards), used to narrow index lookups.</summary>
    public IReadOnlyList<string> NameTerms { get; private init; } = [];

    public IReadOnlySet<string> Extensions { get; private init; } = new HashSet<string>();
    public IReadOnlySet<FileCategory> Categories { get; private init; } = new HashSet<FileCategory>();
    public bool? FoldersOnly { get; private init; }
    public long? MinSize { get; private init; }
    public long? MaxSize { get; private init; }
    public DateTime? ModifiedAfter { get; private init; }
    public DateTime? ModifiedBefore { get; private init; }
    public DateTime? CreatedAfter { get; private init; }
    public DateTime? CreatedBefore { get; private init; }
    public IReadOnlyList<string> ParentFilters { get; private init; } = [];
    public IReadOnlySet<char> Drives { get; private init; } = new HashSet<char>();

    /// <summary>True: only hidden items. False: never hidden items. Null: follow the "show hidden items" setting.</summary>
    public bool? Hidden { get; private init; }

    public FileAttributes RequiredAttributes { get; private init; }
    public FileAttributes ExcludedAttributes { get; private init; }
    public string? Content { get; private init; }

    /// <summary>Problems found while parsing (unknown kinds, bad sizes). Shown to the user; the rest still runs.</summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>Set when everyday words were read as filters, e.g. "PDF files · modified this month".</summary>
    public string? Interpretation { get; private init; }

    /// <summary>True when the query has nothing to match on.</summary>
    public bool IsEmpty => NamePatterns.Count == 0 && Extensions.Count == 0 && Categories.Count == 0 && FoldersOnly is null
        && MinSize is null && MaxSize is null && ModifiedAfter is null && ModifiedBefore is null && CreatedAfter is null
        && CreatedBefore is null && ParentFilters.Count == 0 && Drives.Count == 0 && Hidden is null
        && RequiredAttributes == 0 && ExcludedAttributes == 0 && Content is null;

    /// <summary>Filters that need file data (size, content) cannot match folders.</summary>
    public bool FilesOnly => FoldersOnly == false || Extensions.Count > 0 || Content is not null || MinSize is not null || MaxSize is not null
        || Categories.Any(c => c != FileCategory.Folder);

    /// <summary>True when hidden and system items have to be looked at (hidden:yes or attr:hidden / attr:system).</summary>
    public bool NeedsHiddenItems => Hidden == true || (RequiredAttributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    public static SearchQuery Parse(string text, DateTime? now = null)
    {
        var clock = now ?? DateTime.Now;
        var today = clock.Date;
        var tokens = Tokenize(text).ToList();
        // Everyday words are read on their own, so "PDFs this month size:>10MB" works too.
        var natural = TryParseNatural([.. tokens.Where(IsPlainWord)], today);

        var patterns = new List<Regex>();
        var terms = new List<string>();
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new HashSet<FileCategory>();
        var parents = new List<string>();
        var drives = new HashSet<char>();
        var warnings = new List<string>();
        bool? foldersOnly = null;
        bool? hidden = null;
        long? minSize = null, maxSize = null;
        DateTime? after = null, before = null, createdAfter = null, createdBefore = null;
        FileAttributes required = 0, excluded = 0;
        string? content = null;

        if (natural is not null)
        {
            categories.UnionWith(natural.Categories);
            foldersOnly = natural.FoldersOnly;
            (minSize, maxSize) = (natural.MinSize, natural.MaxSize);
            (after, before) = (natural.ModifiedAfter, natural.ModifiedBefore);
            (createdAfter, createdBefore) = (natural.CreatedAfter, natural.CreatedBefore);
            tokens = [.. tokens.Where(t => !IsPlainWord(t))];
        }

        foreach (var token in tokens)
        {
            var colon = token.IndexOf(':');
            // "C:\path" is not a filter: a key is letters only and longer than one character.
            var key = colon > 1 && token[..colon].All(char.IsAsciiLetter) ? token[..colon].ToLowerInvariant() : string.Empty;
            var value = key.Length > 0 ? token[(colon + 1)..].Trim('"') : token;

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
                        switch (KindWord(k))
                        {
                            case KindMatch.FolderKind: foldersOnly = true; break;
                            case KindMatch.FileKind: foldersOnly = false; break;
                            case KindMatch.Category category: categories.Add(category.Value); break;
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

                case "modified" or "date" or "changed" or "datemodified":
                    if (!TryParseDateFilter(value, clock, out var from, out var to))
                    {
                        warnings.Add($"Can't read date “{value}”. Try modified:week or modified:>2025-01-31.");
                    }
                    else
                    {
                        after = from;
                        before = to;
                    }

                    break;

                case "created" or "datecreated":
                    if (!TryParseDateFilter(value, clock, out var cFrom, out var cTo))
                    {
                        warnings.Add($"Can't read date “{value}”. Try created:thismonth or created:>2025-01-31.");
                    }
                    else
                    {
                        createdAfter = cFrom;
                        createdBefore = cTo;
                    }

                    break;

                case "in" or "folder" or "parent" or "path":
                    if (value.Length > 0)
                    {
                        parents.Add(value);
                    }

                    break;

                case "drive":
                    foreach (var d in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var letter = d.TrimEnd(':', '\\', '/');
                        if (letter.Length == 1 && char.IsAsciiLetter(letter[0]))
                        {
                            drives.Add(char.ToUpperInvariant(letter[0]));
                        }
                        else
                        {
                            warnings.Add($"Can't read drive “{d}”. Try drive:D.");
                        }
                    }

                    break;

                case "hidden":
                    switch (value.ToLowerInvariant())
                    {
                        case "yes" or "true" or "only" or "1": hidden = true; break;
                        case "no" or "false" or "none" or "0": hidden = false; break;
                        default: warnings.Add($"Can't read hidden:“{value}”. Use hidden:yes or hidden:no."); break;
                    }

                    break;

                case "attr" or "attrib" or "attributes":
                    foreach (var a in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var negate = a.StartsWith('-') || a.StartsWith('!');
                        var name = negate ? a[1..] : a;
                        if (AttributeWord(name) is { } attribute)
                        {
                            if (negate)
                            {
                                excluded |= attribute;
                            }
                            else
                            {
                                required |= attribute;
                            }
                        }
                        else
                        {
                            warnings.Add($"Unknown attribute “{name}”.");
                        }
                    }

                    break;

                case "content" or "contains" or "text":
                    if (value.Length > 0)
                    {
                        content = value;
                    }

                    break;

                case "name":
                    if (value.Length > 0)
                    {
                        patterns.Add(ToRegex(value));
                        terms.Add(value);
                    }

                    break;

                default:
                    // ">500MB" alone is a size filter: < and > cannot appear in Windows file names.
                    if (token[0] is '>' or '<' && TryParseRange(token, TryParseSize, out var bareLo, out var bareHi))
                    {
                        minSize = bareLo;
                        maxSize = bareHi;
                    }
                    else if (token.StartsWith("*.", StringComparison.Ordinal) && token.IndexOfAny(['*', '?'], 2) < 0)
                    {
                        // "*.pdf" alone means an extension filter, like Explorer.
                        extensions.Add(token[1..]);
                    }
                    else if (token.Length > 0)
                    {
                        var word = token.Trim('"');
                        if (word.Length > 0)
                        {
                            patterns.Add(ToRegex(word));
                            terms.Add(word);
                        }
                    }

                    break;
            }
        }

        if (hidden == true && (excluded & FileAttributes.Hidden) != 0)
        {
            warnings.Add("hidden:yes and attr:-hidden exclude each other.");
        }

        return new SearchQuery
        {
            Text = text.Trim(),
            NamePatterns = patterns,
            NameTerms = terms,
            Extensions = extensions,
            Categories = categories,
            FoldersOnly = foldersOnly,
            MinSize = minSize,
            MaxSize = maxSize,
            ModifiedAfter = after,
            ModifiedBefore = before,
            CreatedAfter = createdAfter,
            CreatedBefore = createdBefore,
            ParentFilters = parents,
            Drives = drives,
            Hidden = hidden,
            RequiredAttributes = required,
            ExcludedAttributes = excluded,
            Content = content,
            Warnings = warnings,
            Interpretation = natural?.Description,
        };
    }

    /// <summary>Name-level test (everything except content). <paramref name="size"/> is null for folders.</summary>
    public bool MatchesEntry(ReadOnlySpan<char> name, bool isFolder, long? size, DateTime lastWriteLocal) =>
        Matches(new SearchEntry(name, ReadOnlySpan<char>.Empty, isFolder, size, lastWriteLocal, lastWriteLocal, 0));

    /// <summary>Tests everything except <see cref="Content"/>, which needs the file itself.</summary>
    public bool Matches(in SearchEntry entry)
    {
        if (entry.IsFolder ? FilesOnly : FoldersOnly == true)
        {
            return false;
        }

        if (Extensions.Count > 0 || Categories.Count > 0)
        {
            var extension = Path.GetExtension(entry.Name).ToString();
            if (Extensions.Count > 0 && !Extensions.Contains(extension))
            {
                return false;
            }

            if (Categories.Count > 0 && !Categories.Contains(FileTypeRegistry.Describe(extension).Category))
            {
                return false;
            }
        }

        if (MinSize is { } min && entry.Size < min || MaxSize is { } max && entry.Size > max)
        {
            return false;
        }

        if (ModifiedAfter is { } after && entry.LastWriteLocal < after || ModifiedBefore is { } before && entry.LastWriteLocal >= before)
        {
            return false;
        }

        if (CreatedAfter is { } cAfter && entry.CreatedLocal < cAfter || CreatedBefore is { } cBefore && entry.CreatedLocal >= cBefore)
        {
            return false;
        }

        var isHidden = (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        if (Hidden is { } wantHidden && wantHidden != isHidden)
        {
            return false;
        }

        if ((entry.Attributes & RequiredAttributes) != RequiredAttributes || (entry.Attributes & ExcludedAttributes) != 0)
        {
            return false;
        }

        if (Drives.Count > 0)
        {
            var parent = entry.ParentPath;
            if (parent.Length < 2 || parent[1] != ':' || !Drives.Contains(char.ToUpperInvariant(parent[0])))
            {
                return false;
            }
        }

        foreach (var folder in ParentFilters)
        {
            if (!entry.ParentPath.Contains(folder.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (NamePatterns.Count > 0)
        {
            var nameText = entry.Name.ToString();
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

    // ----- Query text editing (used by the filter chips) ------------------------------------------

    /// <summary>
    /// Returns <paramref name="text"/> with every <c>key:value</c> token for any of <paramref name="keys"/> removed
    /// and, unless <paramref name="replacement"/> is empty, <paramref name="replacement"/> appended.
    /// </summary>
    public static string WithFilter(string text, IReadOnlyCollection<string> keys, string? replacement)
    {
        var kept = new List<string>();
        foreach (var token in Tokenize(ToExplicitText(text)))
        {
            var colon = token.IndexOf(':');
            var key = colon > 1 ? token[..colon] : string.Empty;
            var isSize = key.Length == 0 && token[0] is '>' or '<';
            if (keys.Contains(key, StringComparer.OrdinalIgnoreCase) || (isSize && keys.Contains("size", StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            kept.Add(token);
        }

        if (!string.IsNullOrWhiteSpace(replacement))
        {
            kept.Add(replacement.Trim());
        }

        return string.Join(' ', kept);
    }

    /// <summary>Returns the raw value of the first <c>key:value</c> token for one of <paramref name="keys"/>, or null.</summary>
    public static string? FilterValue(string text, params string[] keys)
    {
        foreach (var token in Tokenize(ToExplicitText(text)))
        {
            var colon = token.IndexOf(':');
            if (colon > 1 && keys.Contains(token[..colon], StringComparer.OrdinalIgnoreCase))
            {
                return token[(colon + 1)..].Trim('"');
            }

            // A bare size such as ">500MB" counts as a size filter.
            if (colon < 0 && token[0] is '>' or '<' && keys.Contains("size", StringComparer.OrdinalIgnoreCase))
            {
                return token;
            }
        }

        return null;
    }

    // ----- Parsing helpers ------------------------------------------------------------------------

    /// <summary>A bare word (or a bare size like "&gt;1GB"): not quoted, not key:value, not "*.ext".</summary>
    private static bool IsPlainWord(string token)
    {
        if (token.Contains('"') || token.StartsWith("*.", StringComparison.Ordinal))
        {
            return false;
        }

        var colon = token.IndexOf(':');
        return !(colon > 1 && token[..colon].All(char.IsAsciiLetter));
    }

    internal static IEnumerable<string> Tokenize(string text)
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

    private abstract record KindMatch
    {
        public sealed record FolderKind : KindMatch;
        public sealed record FileKind : KindMatch;
        public sealed record Category(FileCategory Value) : KindMatch;

        public static readonly KindMatch Folder = new FolderKind();
        public static readonly KindMatch File = new FileKind();
    }

    private static KindMatch? KindWord(string word) => word.ToLowerInvariant() switch
    {
        "folder" or "folders" or "dir" or "dirs" or "directory" or "directories" => KindMatch.Folder,
        "file" or "files" => KindMatch.File,
        "image" or "images" or "photo" or "photos" or "picture" or "pictures" or "pic" or "pics" => new KindMatch.Category(FileCategory.Image),
        "video" or "videos" or "movie" or "movies" or "clip" or "clips" => new KindMatch.Category(FileCategory.Video),
        "audio" or "music" or "song" or "songs" or "sound" or "sounds" => new KindMatch.Category(FileCategory.Audio),
        "document" or "documents" or "doc" or "docs" => new KindMatch.Category(FileCategory.Document),
        "spreadsheet" or "spreadsheets" or "sheet" or "sheets" or "excel" => new KindMatch.Category(FileCategory.Spreadsheet),
        "presentation" or "presentations" or "slides" or "slideshow" or "powerpoint" => new KindMatch.Category(FileCategory.Presentation),
        "pdf" or "pdfs" => new KindMatch.Category(FileCategory.Pdf),
        "archive" or "archives" or "zip" or "zips" => new KindMatch.Category(FileCategory.Archive),
        "code" or "source" => new KindMatch.Category(FileCategory.Code),
        "text" or "txt" => new KindMatch.Category(FileCategory.Text),
        "app" or "apps" or "program" or "programs" or "exe" or "executable" => new KindMatch.Category(FileCategory.Executable),
        _ => null,
    };

    private static FileAttributes? AttributeWord(string word) => word.ToLowerInvariant() switch
    {
        "readonly" or "read-only" or "r" => FileAttributes.ReadOnly,
        "hidden" or "h" => FileAttributes.Hidden,
        "system" or "s" => FileAttributes.System,
        "archive" or "a" => FileAttributes.Archive,
        "compressed" or "c" => FileAttributes.Compressed,
        "encrypted" or "e" => FileAttributes.Encrypted,
        "offline" or "o" => FileAttributes.Offline,
        "link" or "reparse" or "junction" or "symlink" => FileAttributes.ReparsePoint,
        "temporary" or "temp" => FileAttributes.Temporary,
        "sparse" => FileAttributes.SparseFile,
        _ => null,
    };

    private sealed class NaturalQuery
    {
        public HashSet<FileCategory> Categories { get; } = [];
        public bool? FoldersOnly { get; set; }
        public long? MinSize { get; set; }
        public long? MaxSize { get; set; }
        public DateTime? ModifiedAfter { get; set; }
        public DateTime? ModifiedBefore { get; set; }
        public DateTime? CreatedAfter { get; set; }
        public DateTime? CreatedBefore { get; set; }
        public string Description { get; set; } = string.Empty;

        /// <summary>The same filters written as key:value tokens.</summary>
        public List<string> ExplicitTokens { get; } = [];
    }

    /// <summary>
    /// Rewrites everyday words ("PDFs this month") as explicit filters ("kind:pdf modified:thismonth"), so
    /// filter chips can replace one part without the words fighting the new filter.
    /// </summary>
    public static string ToExplicitText(string text)
    {
        var tokens = Tokenize(text).ToList();
        var natural = TryParseNatural([.. tokens.Where(IsPlainWord)], DateTime.Now);
        if (natural is null)
        {
            return text.Trim();
        }

        return string.Join(' ', tokens.Where(t => !IsPlainWord(t)).Concat(natural.ExplicitTokens));
    }

    /// <summary>
    /// Reads queries made only of everyday words ("PDFs this month", "videos &gt;1GB", "photos created last year").
    /// Needs a kind word plus a date or size, so a plain name search like "photos" is never reinterpreted.
    /// </summary>
    private static NaturalQuery? TryParseNatural(IReadOnlyList<string> tokens, DateTime today)
    {
        if (tokens.Count < 2 || tokens.Any(t => t.Contains('"') || t.Contains(':')))
        {
            return null;
        }

        var result = new NaturalQuery();
        var parts = new List<string>();
        var hasKind = false;
        var hasFilter = false;
        var dateTarget = "modified";
        string? comparator = null;

        for (var i = 0; i < tokens.Count; i++)
        {
            var word = tokens[i].ToLowerInvariant();
            var next = i + 1 < tokens.Count ? tokens[i + 1].ToLowerInvariant() : null;

            if (KindWord(word) is { } kind)
            {
                hasKind = true;
                switch (kind)
                {
                    case KindMatch.FolderKind:
                        result.FoldersOnly = true;
                        parts.Add("folders");
                        result.ExplicitTokens.Add("kind:folder");
                        break;
                    case KindMatch.FileKind:
                        result.FoldersOnly ??= false;
                        result.ExplicitTokens.Add("kind:file");
                        break;
                    case KindMatch.Category c:
                        result.Categories.Add(c.Value);
                        parts.Add(CategoryLabel(c.Value));
                        result.ExplicitTokens.Add("kind:" + c.Value.ToString().ToLowerInvariant());
                        break;
                }

                continue;
            }

            switch (word)
            {
                case "modified" or "changed" or "edited":
                    dateTarget = "modified";
                    continue;
                case "created" or "made" or "added":
                    dateTarget = "created";
                    continue;
                case "larger" or "bigger" or "over" or "above":
                    comparator = ">";
                    continue;
                case "smaller" or "under" or "below":
                    comparator = "<";
                    continue;
                case "than" or "from" or "in" or "of" or "the":
                    continue;
            }

            string? range = word switch
            {
                "today" => "today",
                "yesterday" => "yesterday",
                "this" or "last" or "past" when next is "week" or "month" or "year" => (word == "this" ? "this" : word == "past" ? "past" : "last") + next,
                _ => null,
            };

            if (range is not null)
            {
                if (word is "this" or "last" or "past")
                {
                    i++; // consumed "week"/"month"/"year"
                }

                var filter = range.StartsWith("past", StringComparison.Ordinal) ? range[4..] : range;
                if (!TryParseDateFilter(filter, today, out var from, out var to))
                {
                    return null;
                }

                if (dateTarget == "created")
                {
                    (result.CreatedAfter, result.CreatedBefore) = (from, to);
                }
                else
                {
                    (result.ModifiedAfter, result.ModifiedBefore) = (from, to);
                }

                result.ExplicitTokens.Add($"{dateTarget}:{filter}");

                parts.Add($"{dateTarget} {DescribeRange(range)}");
                hasFilter = true;
                continue;
            }

            var sizeText = comparator is not null && word[0] is not ('>' or '<') ? comparator + word : word;
            if (sizeText[0] is '>' or '<' && TryParseRange(sizeText, TryParseSize, out var lo, out var hi))
            {
                (result.MinSize, result.MaxSize) = (lo, hi);
                result.ExplicitTokens.Add("size:" + sizeText);
                parts.Add(sizeText[0] == '>' ? $"larger than {word.TrimStart('>', '<', '=')}" : $"smaller than {word.TrimStart('>', '<', '=')}");
                hasFilter = true;
                comparator = null;
                continue;
            }

            return null; // any other word means this is a name search
        }

        if (!hasKind || !hasFilter)
        {
            return null;
        }

        result.Description = string.Join(" · ", parts);
        return result;
    }

    private static string CategoryLabel(FileCategory category) => category switch
    {
        FileCategory.Pdf => "PDF files",
        FileCategory.Image => "images",
        FileCategory.Video => "videos",
        FileCategory.Audio => "audio",
        FileCategory.Document => "documents",
        FileCategory.Spreadsheet => "spreadsheets",
        FileCategory.Presentation => "presentations",
        FileCategory.Archive => "archives",
        FileCategory.Code => "code",
        FileCategory.Text => "text files",
        FileCategory.Executable => "apps",
        _ => category.ToString().ToLowerInvariant(),
    };

    private static string DescribeRange(string range) => range switch
    {
        "today" => "today",
        "yesterday" => "yesterday",
        "thisweek" => "this week",
        "thismonth" => "this month",
        "thisyear" => "this year",
        "lastweek" => "last week",
        "lastmonth" => "last month",
        "lastyear" => "last year",
        "pastweek" => "in the past 7 days",
        "pastmonth" => "in the past 30 days",
        "pastyear" => "in the past 365 days",
        _ => range,
    };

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

    /// <summary>
    /// Reads a date filter into a half-open range [after, before). Relative words: today, yesterday,
    /// week/7d, month/30d, year/365d (rolling); thisweek, thismonth, thisyear (calendar, so far);
    /// lastweek, lastmonth, lastyear (the previous calendar period).
    /// </summary>
    internal static bool TryParseDateFilter(string text, DateTime now, out DateTime? after, out DateTime? before)
    {
        var today = now.Date;
        after = before = null;
        var startOfWeek = today.AddDays(-(((int)today.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7));
        var startOfMonth = new DateTime(today.Year, today.Month, 1);
        var startOfYear = new DateTime(today.Year, 1, 1);
        switch (text.ToLowerInvariant().Replace(" ", string.Empty))
        {
            case "today": after = today; return true;
            case "yesterday": after = today.AddDays(-1); before = today; return true;
            case "week" or "7d": after = today.AddDays(-7); return true;
            case "month" or "30d": after = today.AddDays(-30); return true;
            case "year" or "365d": after = today.AddDays(-365); return true;
            case "thisweek": after = startOfWeek; return true;
            case "thismonth": after = startOfMonth; return true;
            case "thisyear": after = startOfYear; return true;
            case "lastweek": after = startOfWeek.AddDays(-7); before = startOfWeek; return true;
            case "lastmonth": after = startOfMonth.AddMonths(-1); before = startOfMonth; return true;
            case "lastyear": after = startOfYear.AddYears(-1); before = startOfYear; return true;
        }

        static bool ParseDate(string s, out DateTime date)
        {
            var ok = DateTime.TryParseExact(s.Trim(), ["yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out date)
                || DateTime.TryParse(s.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out date)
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
