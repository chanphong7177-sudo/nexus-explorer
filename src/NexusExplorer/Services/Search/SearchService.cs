using System.IO.Enumeration;
using System.Text;

namespace NexusExplorer.Services.Search;

/// <summary>Outcome of a finished (or cancelled) search.</summary>
public sealed record SearchSummary(int Matches, int FoldersScanned, bool HitLimit, TimeSpan Elapsed);

/// <summary>Recursive file search under a folder.</summary>
public interface ISearchService
{
    /// <summary>Most results one search returns; the rest is reported through <see cref="SearchSummary.HitLimit"/>.</summary>
    int MaxResults { get; }

    /// <summary>
    /// Walks <paramref name="root"/> on a background thread. Matches arrive in small batches through
    /// <paramref name="onBatch"/> (called on the background thread) so results show up while it runs.
    /// </summary>
    Task<SearchSummary> SearchAsync(string root, SearchQuery query, bool includeHidden, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken cancellationToken);
}

public sealed class SearchService(INavigationService navigation, IAppLogger log) : ISearchService
{
    private const int BatchSize = 200;
    private const long MaxContentBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(250);

    // File types whose content is searched for content:"...". Binary formats (Office, PDF) need
    // IFilter / Windows Search and are left for the indexed search later.
    private static readonly HashSet<string> ContentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".xml", ".xaml", ".html", ".htm", ".css", ".scss",
        ".js", ".mjs", ".ts", ".tsx", ".jsx", ".cs", ".c", ".h", ".cpp", ".hpp", ".java", ".kt", ".go", ".rs", ".py",
        ".rb", ".php", ".lua", ".sh", ".ps1", ".psm1", ".bat", ".cmd", ".sql", ".yml", ".yaml", ".toml", ".ini", ".cfg",
        ".config", ".csproj", ".props", ".targets", ".sln", ".slnx", ".svg", ".srt", ".vtt", ".tex", ".rst", ".env", ".gitignore",
    };

    public int MaxResults => 10_000;

    public Task<SearchSummary> SearchAsync(string root, SearchQuery query, bool includeHidden, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken cancellationToken) =>
        Task.Run(() => Search(root, query, includeHidden, onBatch, cancellationToken), cancellationToken);

    private SearchSummary Search(string root, SearchQuery query, bool includeHidden, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            MaxRecursionDepth = 64,
        };

        var folders = 0;
        var matches = 0;
        var hitLimit = false;
        var batch = new List<FileItem>(BatchSize);
        var lastFlush = started.Elapsed;

        // FileSystemEnumerable reads name, size, dates and attributes from the directory listing itself,
        // so non-matching entries cost no extra disk access.
        var enumerable = new FileSystemEnumerable<FileItem?>(
            root,
            (ref FileSystemEntry entry) =>
            {
                var isFolder = entry.IsDirectory;
                if (isFolder)
                {
                    folders++;
                }

                var lastWrite = entry.LastWriteTimeUtc.LocalDateTime;
                if (!query.MatchesEntry(entry.FileName, isFolder, isFolder ? null : entry.Length, lastWrite))
                {
                    return null;
                }

                var fullPath = entry.ToFullPath();
                var info = entry.ToFileSystemInfo();
                var hidden = (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                var item = isFolder
                    ? PhysicalFolderContentProvider.CreateFolder((DirectoryInfo)info, entry.Attributes, hidden, navigation)
                    : PhysicalFolderContentProvider.CreateFile((FileInfo)info, entry.Attributes, hidden);
                return Clone(item, Path.GetDirectoryName(fullPath));
            },
            options)
        {
            // Don't descend into legacy junctions ("Application Data" and friends) that loop back on themselves.
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0
                || (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0,
        };

        try
        {
            foreach (var item in enumerable)
            {
                ct.ThrowIfCancellationRequested();
                if (item is null)
                {
                    continue;
                }

                if (query.Content is { } needle && (item.Kind != FileItemKind.File || !ContainsText(item, needle, ct)))
                {
                    continue;
                }

                batch.Add(item);
                if (++matches >= MaxResults)
                {
                    hitLimit = true;
                    break;
                }

                if (batch.Count >= BatchSize || started.Elapsed - lastFlush > BatchInterval)
                {
                    onBatch(batch);
                    batch = new List<FileItem>(BatchSize);
                    lastFlush = started.Elapsed;
                }
            }
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException)
        {
            log.Warn($"Search in {root} stopped: {ex.Message}");
            throw;
        }

        if (batch.Count > 0)
        {
            onBatch(batch);
        }

        return new SearchSummary(matches, folders, hitLimit, started.Elapsed);
    }

    private static FileItem Clone(FileItem item, string? folder) => new()
    {
        Name = item.Name,
        FullPath = item.FullPath,
        Kind = item.Kind,
        Category = item.Category,
        Extension = item.Extension,
        TypeName = item.TypeName,
        SizeBytes = item.SizeBytes,
        DateModified = item.DateModified,
        DateCreated = item.DateCreated,
        IsHidden = item.IsHidden,
        IsReadOnly = item.IsReadOnly,
        Target = item.Target,
        Note = item.Note,
        ContainingFolder = folder,
    };

    /// <summary>Case-insensitive text search inside a text file, streamed in 64 KB chunks.</summary>
    private static bool ContainsText(FileItem item, string needle, CancellationToken ct)
    {
        if (!ContentExtensions.Contains(item.Extension) || item.SizeBytes is null or > MaxContentBytes || item.Note is not null)
        {
            return false; // Note is set for online-only cloud files: never download them to search.
        }

        try
        {
            using var reader = new StreamReader(item.FullPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                new FileStreamOptions { Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 65536 });
            var buffer = new char[65536];
            var carry = string.Empty;
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                // Keep the tail of the previous chunk so a match across the boundary is found.
                var chunk = carry + new string(buffer, 0, read);
                if (chunk.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
                {
                    return true;
                }

                carry = chunk.Length > needle.Length ? chunk[^(needle.Length - 1)..] : chunk;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return false;
    }
}
