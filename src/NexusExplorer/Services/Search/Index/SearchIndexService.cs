using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using Microsoft.Data.Sqlite;
using NexusExplorer.Services.Search.Extraction;

namespace NexusExplorer.Services.Search.Index;

public enum IndexActivity
{
    Idle,
    Scanning,
    ReadingContent,
    Paused,
}

/// <summary>What the indexer is doing right now.</summary>
public sealed record IndexStatus(
    IndexActivity Activity,
    string? RootPath = null,
    long ItemsScanned = 0,
    long ContentDone = 0,
    string? LastError = null,
    DateTimeOffset? LastCompleted = null)
{
    public static IndexStatus Idle { get; } = new(IndexActivity.Idle);

    public string Describe() => Activity switch
    {
        IndexActivity.Scanning => $"Indexing {SearchScope.DisplayName(RootPath ?? string.Empty)}… {ItemsScanned:N0} items checked",
        IndexActivity.ReadingContent => $"Reading text in {SearchScope.DisplayName(RootPath ?? string.Empty)}… {ContentDone:N0} files",
        IndexActivity.Paused => "Indexing paused",
        _ => LastCompleted is { } done ? $"Index up to date · {done.ToLocalTime():t}" : "Index idle",
    };
}

public sealed record IndexAddResult(bool Added, string Message, IndexedRoot? Root);

/// <summary>
/// Local search index of folders the user chose. Runs on one low-priority background thread: a first full
/// scan, then incremental updates from file system notifications and a quick re-check at every start.
/// Never follows junctions or symbolic links, skips Windows folders, never uploads anything.
/// </summary>
public interface ISearchIndexService : IDisposable
{
    /// <summary>Raised on a background thread, at most a few times per second.</summary>
    event EventHandler? StatusChanged;

    /// <summary>Raised on a background thread when locations are added, removed, or change state.</summary>
    event EventHandler? RootsChanged;

    IndexStatus Status { get; }
    IReadOnlyList<IndexedRoot> Roots { get; }
    bool IsPaused { get; }
    string DatabasePath { get; }
    long IndexSizeBytes { get; }

    /// <summary>Loads locations and starts the worker. <paramref name="initialDelay"/> keeps it off the startup path.</summary>
    void Start(TimeSpan initialDelay);

    /// <summary>
    /// For a second NEXUS window: reads the indexed locations so searches use the index, but runs no
    /// indexer (the first window does that) and refuses changes to the locations.
    /// </summary>
    void StartReadOnly();

    bool IsReadOnly { get; }

    Task<IndexAddResult> AddLocationAsync(string path, bool includeContent = true);
    Task RemoveLocationAsync(long rootId);
    void Refresh(long? rootId = null);
    Task RebuildAsync(long? rootId = null);
    void Pause();
    void Resume();

    Task<IReadOnlyList<IndexedRoot>> GetRootsWithCountsAsync();

    /// <summary>The searchable root that contains <paramref name="folder"/> (and has text, if <paramref name="needContent"/>).</summary>
    IndexedRoot? FindCoveringRoot(string folder, bool needContent);

    IEnumerable<IndexHit> Query(SearchQuery query, IReadOnlyList<long> rootIds, IReadOnlyList<string>? scopes, bool includeHidden, CancellationToken cancellationToken);
    long CountPendingContent(IReadOnlyList<long> rootIds);
}

public sealed class SearchIndexService : ISearchIndexService
{
    /// <summary>Folder names that are never indexed (besides Windows-owned folders): huge and machine-made.</summary>
    public static IReadOnlySet<string> ExcludedFolderNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".svn", ".hg", "__pycache__", ".vs", ".idea",
        // App settings and caches under the user profile (Windows Search leaves it out too).
        "AppData",
    };

    private const int CommitEvery = 2_000;
    private const int ContentBatch = 32;
    private static readonly TimeSpan StatusInterval = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan WatchDebounce = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan AvailabilityCheck = TimeSpan.FromMinutes(1);

    private readonly SearchIndexDatabase _db;
    private readonly ContentExtractor _extractor;
    private readonly IAppLogger _log;
    private readonly ISettingsService? _settings;
    private readonly BlockingCollection<IndexJob> _jobs = new(new ConcurrentQueue<IndexJob>());
    private readonly ConcurrentDictionary<long, byte> _queuedScans = new();
    private readonly ManualResetEventSlim _notPaused = new(true);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _watchGate = new();
    private readonly Dictionary<long, FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<long, ConcurrentDictionary<string, byte>> _changedFolders = new();
    private readonly Stopwatch _statusClock = Stopwatch.StartNew();

    private Thread? _worker;
    private Timer? _debounce;
    private Timer? _availability;
    private volatile IReadOnlyList<IndexedRoot> _roots = [];
    private volatile IndexStatus _status = IndexStatus.Idle;
    private CancellationTokenSource? _jobCts;
    private long _currentJobRoot = -1;
    private TimeSpan _lastStatusRaise = TimeSpan.MinValue;
    private DateTimeOffset? _lastCompleted;
    private bool _started;

    public SearchIndexService(IAppLogger log, ISettingsService settings)
        : this(Path.Combine(AppPaths.DataDirectory, "index.db"), ContentExtractor.Default, log, settings)
    {
    }

    public SearchIndexService(string databasePath, ContentExtractor extractor, IAppLogger log, ISettingsService? settings = null)
    {
        _db = new SearchIndexDatabase(databasePath);
        _extractor = extractor;
        _log = log;
        _settings = settings;
    }

    public event EventHandler? StatusChanged;
    public event EventHandler? RootsChanged;

    public IndexStatus Status => _status;
    public IReadOnlyList<IndexedRoot> Roots => _roots;
    public bool IsPaused => !_notPaused.IsSet;
    public bool IsReadOnly { get; private set; }
    public string DatabasePath => _db.FilePath;
    public long IndexSizeBytes => _db.FileSizeBytes();

    /// <summary>Number of jobs waiting (tests use it to wait for the worker).</summary>
    public int QueueLength => _jobs.Count;

    /// <summary>True while a job runs.</summary>
    public bool IsBusy => Interlocked.Read(ref _currentJobRoot) >= 0;

    public void Start(TimeSpan initialDelay)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        if (_settings?.Current.SearchIndexPaused == true)
        {
            _notPaused.Reset();
            _status = new IndexStatus(IndexActivity.Paused);
        }

        _worker = new Thread(WorkerLoop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "NEXUS indexer" };
        _worker.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                ReloadRoots();
                if (initialDelay > TimeSpan.Zero)
                {
                    await Task.Delay(initialDelay, _shutdown.Token).ConfigureAwait(false);
                }

                foreach (var root in _roots)
                {
                    StartWatcher(root);
                    EnqueueScan(root.Id, full: true);
                }

                _availability = new Timer(_ => CheckAvailability(), null, AvailabilityCheck, AvailabilityCheck);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.Error("Search index could not start.", ex);
            }
        });
    }

    public void StartReadOnly()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        IsReadOnly = true;
        _ = Task.Run(ReloadRoots);
    }

    private const string ReadOnlyMessage = "Index locations can only be changed in the first NEXUS window.";

    // ----- Locations ----------------------------------------------------------------------------

    public Task<IndexAddResult> AddLocationAsync(string path, bool includeContent = true) => Task.Run(() =>
    {
        if (IsReadOnly)
        {
            return new IndexAddResult(false, ReadOnlyMessage, null);
        }

        string normalized;
        try
        {
            normalized = SearchScope.Normalize(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new IndexAddResult(false, $"“{path}” is not a valid folder path.", null);
        }

        if (!Directory.Exists(normalized))
        {
            return new IndexAddResult(false, $"“{normalized}” does not exist or is not a folder.", null);
        }

        if (SystemPathGuard.DescribeProtection(normalized) is { } protection)
        {
            return new IndexAddResult(false, protection, null);
        }

        ReloadRoots();
        if (_roots.FirstOrDefault(r => SearchScope.IsSameOrInside(normalized, r.Path)) is { } covering)
        {
            return new IndexAddResult(false, $"Already indexed as part of “{covering.Path}”.", covering);
        }

        // A parent replaces the folders inside it, so nothing is indexed twice.
        var contained = _roots.Where(r => SearchScope.IsSameOrInside(r.Path, normalized)).ToList();
        foreach (var inner in contained)
        {
            CancelJobFor(inner.Id);
            StopWatcher(inner.Id);
            _db.RemoveRoot(inner.Id);
        }

        var id = _db.AddRoot(normalized, includeContent);
        ReloadRoots();
        var root = _roots.First(r => r.Id == id);
        StartWatcher(root);
        EnqueueScan(id, full: true);
        _log.Info($"Index location added: {normalized} (content: {includeContent}).");
        var message = contained.Count > 0
            ? $"Indexing “{normalized}”. It replaces {contained.Count} indexed folder(s) inside it."
            : $"Indexing “{normalized}”. Search uses it as soon as the first pass finishes.";
        return new IndexAddResult(true, message, root);
    });

    public Task RemoveLocationAsync(long rootId) => Task.Run(() =>
    {
        if (IsReadOnly)
        {
            _log.Warn(ReadOnlyMessage);
            return;
        }

        CancelJobFor(rootId);
        StopWatcher(rootId);
        _db.RemoveRoot(rootId);
        _log.Info($"Index location {rootId} removed (index entries only; files untouched).");
        ReloadRoots();
    });

    public void Refresh(long? rootId = null)
    {
        foreach (var root in _roots.Where(r => rootId is null || r.Id == rootId))
        {
            EnqueueScan(root.Id, full: true);
        }
    }

    public Task RebuildAsync(long? rootId = null) => Task.Run(() =>
    {
        if (IsReadOnly)
        {
            _log.Warn(ReadOnlyMessage);
            return;
        }

        foreach (var root in _roots.Where(r => rootId is null || r.Id == rootId).ToList())
        {
            CancelJobFor(root.Id);
            _db.ClearRoot(root.Id);
            EnqueueScan(root.Id, full: true);
        }

        ReloadRoots();
    });

    public void Pause()
    {
        _notPaused.Reset();
        PersistPaused(true);
        SetStatus(_status with { Activity = IndexActivity.Paused }, force: true);
    }

    public void Resume()
    {
        _notPaused.Set();
        PersistPaused(false);
        SetStatus(_status with { Activity = IsBusy ? _status.Activity == IndexActivity.Paused ? IndexActivity.Scanning : _status.Activity : IndexActivity.Idle }, force: true);
    }

    private void PersistPaused(bool paused)
    {
        if (_settings is { } settings && settings.Current.SearchIndexPaused != paused)
        {
            settings.Current.SearchIndexPaused = paused;
            settings.Save();
        }
    }

    public Task<IReadOnlyList<IndexedRoot>> GetRootsWithCountsAsync() => Task.Run(() => _db.GetRoots(withCounts: true));

    public IndexedRoot? FindCoveringRoot(string folder, bool needContent) =>
        _roots.FirstOrDefault(r => r.IsQueryable && (!needContent || r.IncludeContent) && SearchScope.IsSameOrInside(folder, r.Path));

    public IEnumerable<IndexHit> Query(SearchQuery query, IReadOnlyList<long> rootIds, IReadOnlyList<string>? scopes, bool includeHidden, CancellationToken cancellationToken) =>
        _db.Query(query, rootIds, scopes, includeHidden, cancellationToken);

    public long CountPendingContent(IReadOnlyList<long> rootIds) => _db.CountPendingContent(rootIds);

    private void ReloadRoots()
    {
        try
        {
            _roots = _db.GetRoots();
        }
        catch (Exception ex)
        {
            _log.Error("Search index locations could not be read.", ex);
        }

        RootsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- Jobs ------------------------------------------------------------------------------------

    private abstract record IndexJob(long RootId);
    private sealed record ScanJob(long RootId) : IndexJob(RootId);
    private sealed record FolderJob(long RootId, IReadOnlyCollection<string> Folders) : IndexJob(RootId);

    private void EnqueueScan(long rootId, bool full)
    {
        if (full && !_queuedScans.TryAdd(rootId, 0))
        {
            return; // a full scan of this root is already waiting
        }

        if (!_jobs.IsAddingCompleted)
        {
            _jobs.Add(new ScanJob(rootId));
        }
    }

    private void CancelJobFor(long rootId)
    {
        if (Interlocked.Read(ref _currentJobRoot) == rootId)
        {
            _jobCts?.Cancel();
        }
    }

    private void WorkerLoop()
    {
        try
        {
            foreach (var job in _jobs.GetConsumingEnumerable(_shutdown.Token))
            {
                if (job is ScanJob)
                {
                    _queuedScans.TryRemove(job.RootId, out _);
                }

                var root = _db.GetRoots().FirstOrDefault(r => r.Id == job.RootId);
                if (root is null)
                {
                    continue; // removed while waiting
                }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                _jobCts = cts;
                Interlocked.Exchange(ref _currentJobRoot, root.Id);
                try
                {
                    switch (job)
                    {
                        case ScanJob:
                            ScanRoot(root, null, cts.Token);
                            break;
                        case FolderJob folders when root.IsQueryable:
                            ScanRoot(root, folders.Folders, cts.Token);
                            break;
                        case FolderJob:
                            EnqueueScan(root.Id, full: true); // first scan not done yet: do it whole
                            continue;
                    }

                    ReadContent(root, cts.Token);
                    _lastCompleted = DateTimeOffset.Now;
                }
                catch (OperationCanceledException) when (!_shutdown.IsCancellationRequested)
                {
                    _log.Info($"Indexing of {root.Path} was stopped.");
                    TrySetState(root.Id, root.LastScan is null ? IndexRootState.Pending : IndexRootState.Ready);
                }
                catch (RootUnavailableException)
                {
                    _log.Info($"Index location {root.Path} is not available right now; its entries are kept.");
                    TrySetState(root.Id, IndexRootState.Unavailable, "Not available right now (drive unplugged or offline).");
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 13)
                {
                    _log.Error("Disk is full: indexing paused.", ex);
                    TrySetState(root.Id, IndexRootState.Error, "The disk with the index is full.");
                    Pause();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.Error($"Indexing {root.Path} failed.", ex);
                    TrySetState(root.Id, IndexRootState.Error, ex.Message);
                    SetStatus(_status with { LastError = ex.Message }, force: true);
                }
                finally
                {
                    Interlocked.Exchange(ref _currentJobRoot, -1);
                    _jobCts = null;
                    ReloadRoots();
                    SetStatus(new IndexStatus(IsPaused ? IndexActivity.Paused : IndexActivity.Idle, LastError: _status.LastError, LastCompleted: _lastCompleted), force: true);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void TrySetState(long rootId, IndexRootState state, string? error = null)
    {
        try
        {
            _db.SetRootState(rootId, state, error);
        }
        catch (Exception ex)
        {
            _log.Warn("Index state could not be saved.", ex);
        }
    }

    private sealed class RootUnavailableException : Exception;

    private void WaitIfPaused(CancellationToken ct)
    {
        if (!_notPaused.IsSet)
        {
            SetStatus(_status with { Activity = IndexActivity.Paused }, force: true);
            _notPaused.Wait(ct);
        }

        ct.ThrowIfCancellationRequested();
    }

    // ----- Scanning --------------------------------------------------------------------------------

    private readonly record struct DiskEntry(string Name, bool IsFolder, long Size, long ModifiedTicks, long CreatedTicks, FileAttributes Attributes);

    /// <summary>
    /// Brings the index of <paramref name="root"/> in line with the disk, one folder at a time: rows that changed
    /// are updated, new ones inserted, missing ones deleted. <paramref name="folders"/> limits the pass to those
    /// folders (from change notifications); new subfolders found on the way are always scanned whole.
    /// </summary>
    private void ScanRoot(IndexedRoot root, IReadOnlyCollection<string>? folders, CancellationToken ct)
    {
        if (!Directory.Exists(root.Path))
        {
            throw new RootUnavailableException();
        }

        var watch = Stopwatch.StartNew();
        _db.SetRootState(root.Id, IndexRootState.Scanning);
        SetStatus(new IndexStatus(IndexActivity.Scanning, root.Path, LastCompleted: _lastCompleted), force: true);

        using var connection = _db.Open();
        var transaction = connection.BeginTransaction();
        var changes = 0;
        long scanned = 0;
        var full = folders is null;
        var stack = new Stack<(string Folder, bool Recurse)>();
        if (full)
        {
            stack.Push((root.Path, true));
        }
        else
        {
            foreach (var folder in folders!)
            {
                if (SearchScope.IsSameOrInside(folder, root.Path) && !IsInsideSkippedFolder(folder, root.Path))
                {
                    stack.Push((folder, false));
                }
            }
        }

        try
        {
            while (stack.Count > 0)
            {
                WaitIfPaused(ct);
                var (folder, recurse) = stack.Pop();
                var key = SearchScope.Normalize(folder);

                if (!TryList(key, out var onDisk, out var missing))
                {
                    if (missing)
                    {
                        if (!Directory.Exists(root.Path))
                        {
                            throw new RootUnavailableException();
                        }

                        if (!string.Equals(key, root.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            SearchIndexDatabase.DeleteSubtree(connection, transaction, key);
                            changes++;
                            // The folder vanished: its parent lost a child, so look at the parent too.
                            if (!full && Path.GetDirectoryName(key) is { } parent && SearchScope.IsSameOrInside(parent, root.Path))
                            {
                                stack.Push((parent, false));
                            }
                        }
                    }

                    continue; // access denied: keep what is indexed, the user may not see it anyway
                }

                var known = SearchIndexDatabase.GetChildren(connection, transaction, key);
                foreach (var entry in onDisk)
                {
                    scanned++;
                    if (entry.IsFolder && IsSkippedFolder(entry.Name))
                    {
                        if (known.Remove(entry.Name, out var skipped))
                        {
                            SearchIndexDatabase.DeleteSubtree(connection, transaction, Path.Join(key, skipped.Name));
                            changes++;
                        }

                        continue;
                    }

                    var path = Path.Join(key, entry.Name);
                    var isLink = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (known.Remove(entry.Name, out var stamp))
                    {
                        if (stamp.IsFolder != entry.IsFolder)
                        {
                            SearchIndexDatabase.DeleteSubtree(connection, transaction, path);
                            Insert(connection, transaction, root, key, path, entry);
                            changes++;
                            if (entry.IsFolder && !isLink)
                            {
                                stack.Push((path, true));
                            }
                        }
                        else
                        {
                            if (stamp.Size != entry.Size || stamp.ModifiedTicks != entry.ModifiedTicks || stamp.CreatedTicks != entry.CreatedTicks
                                || stamp.Attributes != (int)entry.Attributes || !string.Equals(stamp.Name, entry.Name, StringComparison.Ordinal))
                            {
                                Update(connection, transaction, root, stamp, path, entry);
                                changes++;
                            }

                            if (entry.IsFolder && !isLink && (recurse || full))
                            {
                                stack.Push((path, true));
                            }
                        }
                    }
                    else
                    {
                        Insert(connection, transaction, root, key, path, entry);
                        changes++;
                        // Junctions and symbolic links are listed but never followed (no loops, no surprises).
                        if (entry.IsFolder && !isLink)
                        {
                            stack.Push((path, true));
                        }
                    }

                    if (changes >= CommitEvery)
                    {
                        transaction.Commit();
                        transaction.Dispose();
                        transaction = connection.BeginTransaction();
                        changes = 0;
                    }
                }

                foreach (var gone in known.Values)
                {
                    if (gone.IsFolder)
                    {
                        SearchIndexDatabase.DeleteSubtree(connection, transaction, Path.Join(key, gone.Name));
                    }
                    else
                    {
                        SearchIndexDatabase.DeleteEntry(connection, transaction, gone.Id);
                    }

                    changes++;
                }

                SetStatus(new IndexStatus(IndexActivity.Scanning, root.Path, scanned, LastCompleted: _lastCompleted));
            }

            transaction.Commit();
        }
        finally
        {
            transaction.Dispose();
        }

        if (full)
        {
            _db.CompleteScan(root.Id, watch.Elapsed);
            _log.Info($"Indexed {root.Path}: {scanned:N0} items checked in {watch.Elapsed.TotalSeconds:0.0} s.");
        }
        else
        {
            _db.SetRootState(root.Id, IndexRootState.Ready);
        }
    }

    private static bool IsSkippedFolder(string name) =>
        SystemPathGuard.SystemFolderNames.Contains(name) || ExcludedFolderNames.Contains(name);

    /// <summary>True when a folder below <paramref name="rootPath"/> goes through a skipped folder (node_modules, .git, ...).</summary>
    private static bool IsInsideSkippedFolder(string folder, string rootPath)
    {
        var relative = Path.GetRelativePath(rootPath, folder);
        return relative != "." && relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Any(IsSkippedFolder);
    }

    /// <summary>Lists one folder without following anything. False when it cannot be read; <paramref name="missing"/> tells why.</summary>
    private static bool TryList(string folder, out List<DiskEntry> entries, out bool missing)
    {
        entries = [];
        missing = false;
        if (SystemPathGuard.IsSystemLocation(folder))
        {
            return false;
        }

        try
        {
            var enumerable = new FileSystemEnumerable<DiskEntry>(
                folder,
                (ref FileSystemEntry e) => new DiskEntry(
                    e.FileName.ToString(),
                    e.IsDirectory,
                    e.IsDirectory ? 0 : e.Length,
                    e.LastWriteTimeUtc.UtcTicks,
                    e.CreationTimeUtc.UtcTicks,
                    e.Attributes),
                new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    // Errors must surface: an unreadable folder must not look empty, or its entries would be deleted.
                    IgnoreInaccessible = false,
                    AttributesToSkip = 0,
                    ReturnSpecialDirectories = false,
                });
            entries.AddRange(enumerable);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            missing = true;
            return false;
        }
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070015) or unchecked((int)0x80070003) or unchecked((int)0x80070002))
        {
            missing = true; // device not ready / path not found
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private ContentState InitialContentState(IndexedRoot root, string path, in DiskEntry entry)
    {
        if (entry.IsFolder || !root.IncludeContent)
        {
            return ContentState.None;
        }

        var extension = Path.GetExtension(path);
        if (!ContentExtractor.IsSupported(extension))
        {
            return ContentState.None;
        }

        return ContentExtractor.IsOnlineOnly(entry.Attributes) || entry.Size > _extractor.SizeLimit(extension)
            ? ContentState.Skipped
            : ContentState.Pending;
    }

    private void Insert(SqliteConnection connection, SqliteTransaction transaction, IndexedRoot root, string parent, string path, in DiskEntry entry)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO entries (root_id, path, parent, name, ext, is_dir, size, created_utc, modified_utc, attributes, content_state)
            VALUES ($r, $path, $parent, $name, $ext, $dir, $size, $created, $modified, $attr, $content)
            ON CONFLICT(path) DO UPDATE SET root_id = excluded.root_id, parent = excluded.parent, name = excluded.name, ext = excluded.ext,
                is_dir = excluded.is_dir, size = excluded.size, created_utc = excluded.created_utc, modified_utc = excluded.modified_utc,
                attributes = excluded.attributes, content_state = excluded.content_state;
            """;
        command.Parameters.AddWithValue("$r", root.Id);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$parent", parent);
        command.Parameters.AddWithValue("$name", entry.Name);
        command.Parameters.AddWithValue("$ext", entry.IsFolder ? string.Empty : Path.GetExtension(entry.Name));
        command.Parameters.AddWithValue("$dir", entry.IsFolder ? 1 : 0);
        command.Parameters.AddWithValue("$size", entry.Size);
        command.Parameters.AddWithValue("$created", entry.CreatedTicks);
        command.Parameters.AddWithValue("$modified", entry.ModifiedTicks);
        command.Parameters.AddWithValue("$attr", (int)entry.Attributes);
        command.Parameters.AddWithValue("$content", (int)InitialContentState(root, path, entry));
        command.ExecuteNonQuery();
    }

    private void Update(SqliteConnection connection, SqliteTransaction transaction, IndexedRoot root, IndexEntryStamp stamp, string path, in DiskEntry entry)
    {
        // A changed file gets its text read again; the old text is dropped now so it cannot match stale words.
        var contentChanged = stamp.Size != entry.Size || stamp.ModifiedTicks != entry.ModifiedTicks;
        var content = contentChanged ? InitialContentState(root, path, entry) : stamp.Content;
        if (contentChanged)
        {
            using var dropText = connection.CreateCommand();
            dropText.Transaction = transaction;
            dropText.CommandText = "DELETE FROM entry_text WHERE rowid = $id;";
            dropText.Parameters.AddWithValue("$id", stamp.Id);
            dropText.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE entries SET name = $name, size = $size, created_utc = $created, modified_utc = $modified, attributes = $attr, content_state = $content
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", stamp.Id);
        command.Parameters.AddWithValue("$name", entry.Name);
        command.Parameters.AddWithValue("$size", entry.Size);
        command.Parameters.AddWithValue("$created", entry.CreatedTicks);
        command.Parameters.AddWithValue("$modified", entry.ModifiedTicks);
        command.Parameters.AddWithValue("$attr", (int)entry.Attributes);
        command.Parameters.AddWithValue("$content", (int)content);
        command.ExecuteNonQuery();
    }

    // ----- Content ---------------------------------------------------------------------------------

    private void ReadContent(IndexedRoot root, CancellationToken ct)
    {
        if (!root.IncludeContent)
        {
            return;
        }

        using var connection = _db.Open();
        long done = 0;
        while (true)
        {
            WaitIfPaused(ct);
            var batch = SearchIndexDatabase.NextContentBatch(connection, root.Id, ContentBatch);
            if (batch.Count == 0)
            {
                break;
            }

            SetStatus(new IndexStatus(IndexActivity.ReadingContent, root.Path, 0, done, LastCompleted: _lastCompleted));

            // Each file's text is written right away, so at most one document's text is held in memory.
            using var transaction = connection.BeginTransaction();
            foreach (var (id, path) in batch)
            {
                WaitIfPaused(ct);
                var result = _extractor.Extract(path, ContentExtractor.DefaultMaxChars, ct);
                var state = result.Status switch
                {
                    ExtractionStatus.Ok => ContentState.Indexed,
                    ExtractionStatus.Failed => ContentState.Failed,
                    _ => ContentState.Skipped,
                };
                SearchIndexDatabase.StoreContent(connection, transaction, id, state, result.Text);
                done++;
            }

            transaction.Commit();
        }

        if (done > 0)
        {
            _log.Info($"Read text of {done:N0} files in {root.Path}.");
        }
    }

    // ----- Watching --------------------------------------------------------------------------------

    private void StartWatcher(IndexedRoot root)
    {
        lock (_watchGate)
        {
            if (_watchers.ContainsKey(root.Id) || !Directory.Exists(root.Path))
            {
                return;
            }

            try
            {
                var watcher = new FileSystemWatcher(root.Path)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
                };
                var id = root.Id;
                watcher.Created += (_, e) => NoteChange(id, e.FullPath);
                watcher.Deleted += (_, e) => NoteChange(id, e.FullPath);
                watcher.Changed += (_, e) => NoteChange(id, e.FullPath);
                watcher.Renamed += (_, e) =>
                {
                    NoteChange(id, e.OldFullPath);
                    NoteChange(id, e.FullPath);
                };
                watcher.Error += (_, e) =>
                {
                    // Buffer overflow or the drive went away: a full pass sorts it out.
                    _log.Warn($"Index watcher for {root.Path} reported an error; rescanning.", e.GetException());
                    StopWatcher(id);
                    EnqueueScan(id, full: true);
                };
                watcher.EnableRaisingEvents = true;
                _watchers[root.Id] = watcher;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                _log.Warn($"Cannot watch {root.Path} for changes; it is re-checked at every start.", ex);
            }
        }
    }

    private void StopWatcher(long rootId)
    {
        lock (_watchGate)
        {
            if (_watchers.Remove(rootId, out var watcher))
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
        }
    }

    private void NoteChange(long rootId, string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent)
        {
            return;
        }

        var set = _changedFolders.GetOrAdd(rootId, _ => new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase));
        set[parent] = 0;
        _debounce ??= new Timer(_ => FlushChanges(), null, Timeout.Infinite, Timeout.Infinite);
        _debounce.Change(WatchDebounce, Timeout.InfiniteTimeSpan);
    }

    private void FlushChanges()
    {
        foreach (var (rootId, set) in _changedFolders)
        {
            if (_changedFolders.TryRemove(rootId, out var folders) && !folders.IsEmpty && !_jobs.IsAddingCompleted)
            {
                _jobs.Add(new FolderJob(rootId, folders.Keys.ToList()));
            }
        }
    }

    private void CheckAvailability()
    {
        foreach (var root in _roots)
        {
            if (root.State == IndexRootState.Unavailable && Directory.Exists(root.Path))
            {
                StartWatcher(root);
                EnqueueScan(root.Id, full: true);
            }
        }
    }

    // ----- Status ----------------------------------------------------------------------------------

    private void SetStatus(IndexStatus status, bool force = false)
    {
        _status = status;
        var now = _statusClock.Elapsed;
        if (force || now - _lastStatusRaise >= StatusInterval)
        {
            _lastStatusRaise = now;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _jobs.CompleteAdding();
        _notPaused.Set();
        _debounce?.Dispose();
        _availability?.Dispose();
        lock (_watchGate)
        {
            foreach (var watcher in _watchers.Values)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
        }

        _worker?.Join(TimeSpan.FromSeconds(3));
    }
}
