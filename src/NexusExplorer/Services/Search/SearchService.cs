using System.IO.Enumeration;
using System.Text;
using NexusExplorer.Services.Search.Extraction;
using NexusExplorer.Services.Search.Index;

namespace NexusExplorer.Services.Search;

/// <summary>Outcome of a finished (or cancelled) search.</summary>
/// <param name="IndexedFolders">Scope folders answered from the index.</param>
/// <param name="LiveFolders">Scope folders walked on disk.</param>
/// <param name="ContentPending">Files in indexed scopes whose text is not read yet (a content search may miss them).</param>
/// <param name="MissingFolders">Scope folders that do not exist right now.</param>
public sealed record SearchSummary(
    int Matches,
    int FoldersScanned,
    bool HitLimit,
    TimeSpan Elapsed,
    int IndexedFolders = 0,
    int LiveFolders = 0,
    long ContentPending = 0,
    IReadOnlyList<string>? MissingFolders = null);

/// <summary>What to search and where.</summary>
public sealed record SearchRequest(SearchScope Scope, SearchQuery Query, bool IncludeHidden);

/// <summary>Recursive file search: from the local index where a location is indexed, otherwise by walking the folders.</summary>
public interface ISearchService
{
    /// <summary>Most results one search returns; the rest is reported through <see cref="SearchSummary.HitLimit"/>.</summary>
    int MaxResults { get; }

    /// <summary>
    /// Runs on a background thread. Matches arrive in small batches through <paramref name="onBatch"/>
    /// (called on the background thread) so results show up while it runs.
    /// </summary>
    Task<SearchSummary> SearchAsync(SearchRequest request, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken cancellationToken);

    /// <summary>One folder and its subfolders.</summary>
    Task<SearchSummary> SearchAsync(string root, SearchQuery query, bool includeHidden, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken cancellationToken);
}

public sealed class SearchService(INavigationService navigation, IAppLogger log, ISearchIndexService? index = null) : ISearchService
{
    private const int BatchSize = 200;
    private const int SnippetRadius = 60;
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(250);

    public int MaxResults => 10_000;

    public ContentExtractor Extractor { get; init; } = ContentExtractor.Default;

    public Task<SearchSummary> SearchAsync(string root, SearchQuery query, bool includeHidden, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken cancellationToken) =>
        SearchAsync(new SearchRequest(SearchScope.ForFolder(root), query, includeHidden), onBatch, cancellationToken);

    public Task<SearchSummary> SearchAsync(SearchRequest request, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken cancellationToken) =>
        Task.Run(() => Search(request, onBatch, cancellationToken), cancellationToken);

    private sealed class Run(Action<IReadOnlyList<FileItem>> onBatch, int maxResults)
    {
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private List<FileItem> _batch = new(BatchSize);
        private TimeSpan _lastFlush;

        public int Matches { get; private set; }
        public int Folders { get; set; }
        public bool HitLimit { get; private set; }
        public TimeSpan Elapsed => _clock.Elapsed;

        /// <summary>Adds a match; false once the result limit is reached.</summary>
        public bool Add(FileItem item)
        {
            if (!_seen.Add(item.FullPath))
            {
                return true; // already found through another scope
            }

            _batch.Add(item);
            if (++Matches >= maxResults)
            {
                HitLimit = true;
                return false;
            }

            if (_batch.Count >= BatchSize || _clock.Elapsed - _lastFlush > BatchInterval)
            {
                Flush();
            }

            return true;
        }

        public void Flush()
        {
            if (_batch.Count > 0)
            {
                onBatch(_batch);
                _batch = new List<FileItem>(BatchSize);
            }

            _lastFlush = _clock.Elapsed;
        }
    }

    private SearchSummary Search(SearchRequest request, Action<IReadOnlyList<FileItem>> onBatch, CancellationToken ct)
    {
        var query = request.Query;
        var run = new Run(onBatch, MaxResults);
        var needContent = query.Content is not null;
        var includeHidden = request.IncludeHidden || query.NeedsHiddenItems;
        var missing = new List<string>();

        // Split the scope: folders inside an indexed location are answered by the index, the rest is walked.
        var indexed = new Dictionary<long, List<string>?>();
        var live = new List<string>();
        if (request.Scope.AllIndexed)
        {
            foreach (var root in index?.Roots ?? [])
            {
                if (root.IsQueryable && (!needContent || root.IncludeContent))
                {
                    indexed[root.Id] = null;
                }
            }
        }
        else
        {
            foreach (var folder in request.Scope.Folders)
            {
                if (index?.FindCoveringRoot(folder, needContent) is { } root)
                {
                    if (!indexed.TryGetValue(root.Id, out var list) || list is not null)
                    {
                        indexed[root.Id] = list ??= [];
                        list.Add(folder);
                    }
                }
                else if (Directory.Exists(folder))
                {
                    live.Add(folder);
                }
                else
                {
                    missing.Add(folder);
                }
            }
        }

        long pending = 0;
        try
        {
            foreach (var (rootId, scopes) in indexed)
            {
                ct.ThrowIfCancellationRequested();
                if (!SearchIndex(rootId, scopes, query, includeHidden, run, ct))
                {
                    break;
                }
            }

            if (needContent && indexed.Count > 0 && index is not null)
            {
                pending = index.CountPendingContent([.. indexed.Keys]);
            }

            if (!run.HitLimit)
            {
                foreach (var folder in live)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SearchFolder(folder, query, includeHidden, run, ct))
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            run.Flush();
        }

        var scopeCount = request.Scope.AllIndexed ? indexed.Count : indexed.Values.Sum(v => v?.Count ?? 1);
        return new SearchSummary(run.Matches, run.Folders, run.HitLimit, run.Elapsed, scopeCount, live.Count, pending, missing);
    }

    // ----- Index -----------------------------------------------------------------------------------

    private bool SearchIndex(long rootId, IReadOnlyList<string>? scopes, SearchQuery query, bool includeHidden, Run run, CancellationToken ct)
    {
        foreach (var hit in index!.Query(query, [rootId], scopes, includeHidden, ct))
        {
            var created = hit.CreatedUtc.ToLocalTime();
            var modified = hit.ModifiedUtc.ToLocalTime();
            var entry = new SearchEntry(hit.Name, hit.Parent, hit.IsFolder, hit.IsFolder ? null : hit.Size, modified, created, hit.Attributes);
            if (!query.Matches(entry))
            {
                continue;
            }

            if (!run.Add(FromIndex(hit, created, modified)))
            {
                return false;
            }
        }

        return true;
    }

    private FileItem FromIndex(IndexHit hit, DateTime created, DateTime modified)
    {
        var hidden = (hit.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        if (hit.IsFolder)
        {
            return new FileItem
            {
                Name = hit.Name,
                FullPath = hit.Path,
                Kind = FileItemKind.Folder,
                Category = FileCategory.Folder,
                TypeName = (hit.Attributes & FileAttributes.ReparsePoint) != 0 ? "Folder link" : "File folder",
                DateModified = modified,
                DateCreated = created,
                IsHidden = hidden,
                IsReadOnly = (hit.Attributes & FileAttributes.ReadOnly) != 0,
                Target = navigation.FromPath(hit.Path),
                ContainingFolder = hit.Parent,
            };
        }

        var extension = Path.GetExtension(hit.Name);
        var (category, typeName) = FileTypeRegistry.Describe(extension);
        return new FileItem
        {
            Name = hit.Name,
            FullPath = hit.Path,
            Kind = FileItemKind.File,
            Category = category,
            Extension = extension,
            TypeName = typeName,
            SizeBytes = hit.Size,
            DateModified = modified,
            DateCreated = created,
            IsHidden = hidden,
            IsReadOnly = (hit.Attributes & FileAttributes.ReadOnly) != 0,
            Note = ContentExtractor.IsOnlineOnly(hit.Attributes) ? "Online-only (cloud file)" : null,
            ContainingFolder = hit.Parent,
            Snippet = CleanSnippet(hit.Snippet),
        };
    }

    // ----- Live walk ---------------------------------------------------------------------------------

    private bool SearchFolder(string root, SearchQuery query, bool includeHidden, Run run, CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            MaxRecursionDepth = 64,
        };

        // FileSystemEnumerable reads name, size, dates and attributes from the directory listing itself,
        // so non-matching entries cost no extra disk access.
        var enumerable = new FileSystemEnumerable<FileItem?>(
            root,
            (ref FileSystemEntry entry) =>
            {
                var isFolder = entry.IsDirectory;
                if (isFolder)
                {
                    run.Folders++;
                }

                var candidate = new SearchEntry(entry.FileName, entry.Directory, isFolder, isFolder ? null : entry.Length,
                    entry.LastWriteTimeUtc.LocalDateTime, entry.CreationTimeUtc.LocalDateTime, entry.Attributes);
                if (!query.Matches(candidate))
                {
                    return null;
                }

                var fullPath = entry.ToFullPath();
                var info = entry.ToFileSystemInfo();
                var hidden = (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                var item = isFolder
                    ? PhysicalFolderContentProvider.CreateFolder((DirectoryInfo)info, entry.Attributes, hidden, navigation)
                    : PhysicalFolderContentProvider.CreateFile((FileInfo)info, entry.Attributes, hidden);
                return Clone(item, Path.GetDirectoryName(fullPath), null);
            },
            options)
        {
            // Never descend into junctions or symbolic links (they can loop or lead outside the scope),
            // nor into Windows-owned folders such as $Recycle.Bin and System Volume Information.
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0
                && !SystemPathGuard.SystemFolderNames.Contains(entry.FileName.ToString()),
        };

        try
        {
            foreach (var found in enumerable)
            {
                ct.ThrowIfCancellationRequested();
                if (found is null)
                {
                    continue;
                }

                var item = found;
                if (query.Content is { } needle)
                {
                    if (item.Kind != FileItemKind.File || FindText(item, needle, ct) is not { } snippet)
                    {
                        continue;
                    }

                    item = Clone(item, item.ContainingFolder, snippet);
                }

                if (!run.Add(item))
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
            log.Warn($"Search in {root} stopped: {ex.Message}");
        }

        return true;
    }

    private static FileItem Clone(FileItem item, string? folder, string? snippet) => new()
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
        Snippet = snippet ?? item.Snippet,
    };

    /// <summary>
    /// Looks for <paramref name="needle"/> in the file's text. Returns a short excerpt around the first match,
    /// or null. Online-only cloud files are never opened (that would download them).
    /// </summary>
    private string? FindText(FileItem item, string needle, CancellationToken ct)
    {
        if (item.Note is not null || !ContentExtractor.IsSupported(item.Extension) || item.SizeBytes is not { } size || size > Extractor.SizeLimit(item.Extension))
        {
            return null;
        }

        if (ContentExtractor.IsTextExtension(item.Extension) && !item.Extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            return FindInTextFile(item.FullPath, needle, ct);
        }

        var result = Extractor.Extract(item.FullPath, ContentExtractor.DefaultMaxChars, ct);
        if (result.Status != ExtractionStatus.Ok)
        {
            return null;
        }

        var at = result.Text.IndexOf(needle, StringComparison.CurrentCultureIgnoreCase);
        return at < 0 ? null : Excerpt(result.Text, at, needle.Length);
    }

    /// <summary>Case-insensitive text search inside a text file, streamed in 64 KB chunks.</summary>
    private static string? FindInTextFile(string path, string needle, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                new FileStreamOptions { Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 65536 });
            var buffer = new char[65536];
            var carry = string.Empty;
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                // Keep the tail of the previous chunk so a match across the boundary is found.
                var chunk = carry + new string(buffer, 0, read);
                var at = chunk.IndexOf(needle, StringComparison.CurrentCultureIgnoreCase);
                if (at >= 0)
                {
                    return Excerpt(chunk, at, needle.Length);
                }

                carry = chunk.Length > needle.Length ? chunk[^Math.Max(needle.Length - 1, SnippetRadius)..] : chunk;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    internal static string Excerpt(string text, int at, int length)
    {
        var start = Math.Max(0, at - SnippetRadius);
        var end = Math.Min(text.Length, at + length + SnippetRadius);
        var excerpt = CleanSnippet(text[start..end])!;
        return (start > 0 ? "…" : string.Empty) + excerpt + (end < text.Length ? "…" : string.Empty);
    }

    /// <summary>One line, collapsed spaces.</summary>
    private static string? CleanSnippet(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
