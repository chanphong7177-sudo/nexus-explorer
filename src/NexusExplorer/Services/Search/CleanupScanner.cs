using System.Diagnostics;
using Microsoft.Win32;

namespace NexusExplorer.Services.Search;

/// <summary>Why the cleanup scanner suggests an item. Each item lands in exactly one kind (first match wins, in this order).</summary>
public enum CleanupKind
{
    /// <summary>Leftovers that are safe to lose: temp files, unfinished downloads, crash dumps, thumbnail caches.</summary>
    Junk,
    /// <summary>Big files (at or above the size threshold) that have not been used for the chosen time.</summary>
    LargeOld,
    /// <summary>Any other file that has not been used for the chosen time.</summary>
    Unused,
    /// <summary>Folders with no files anywhere inside them (only the topmost empty folder is listed).</summary>
    EmptyFolder,
}

/// <summary>Whether NTFS records the "last opened" (last access) time on this PC.</summary>
public enum LastAccessTracking
{
    Enabled,
    Disabled,
    Unknown,
}

/// <summary>One suggestion. <see cref="Modified"/> is kept so removal can refuse a file that changed after the scan.</summary>
public sealed record CleanupItem(
    string Name,
    string FullPath,
    bool IsFolder,
    long Bytes,
    DateTimeOffset LastUsed,
    DateTimeOffset Modified,
    CleanupKind Kind,
    string Reason,
    FileCategory Category);

/// <param name="UnusedDays">A file counts as unused when its "last used" date is older than this many days.</param>
/// <param name="LargeFileBytes">Unused files at or above this size are listed as <see cref="CleanupKind.LargeOld"/>.</param>
/// <param name="UseLastAccess">Count the NTFS last-access (opened) time as use. Ignored when tracking is off.</param>
/// <param name="IncludeHidden">Also suggest hidden files (well-known junk such as Thumbs.db is suggested either way).</param>
/// <param name="JunkMinAge">Junk younger than this is left alone, because a running program may still be using it.</param>
/// <param name="MaxItemsPerKind">Cap on listed items per kind (the largest are kept). Totals always count everything.</param>
public sealed record CleanupOptions(
    int UnusedDays,
    long LargeFileBytes,
    bool UseLastAccess,
    bool IncludeHidden,
    TimeSpan JunkMinAge,
    int MaxItemsPerKind = 10_000);

public sealed record CleanupKindTotal(CleanupKind Kind, int Count, long Bytes, int Listed);

public sealed record CleanupScanProgress(int FilesScanned, int FoldersScanned, int Found, long FoundBytes, string CurrentFolder);

/// <param name="Items">Listed suggestions, biggest first within each kind.</param>
/// <param name="UsedLastAccess">True when last-access times were counted as use.</param>
/// <param name="RootIsProtected">The scanned folder is inside Windows, Program Files or app data (and is not a temp folder).</param>
/// <param name="RootIsTemp">The scanned folder is a Windows temp folder: every old file in it counts as junk.</param>
public sealed record CleanupReport(
    IReadOnlyList<CleanupItem> Items,
    IReadOnlyList<CleanupKindTotal> Totals,
    int FilesScanned,
    int FoldersScanned,
    int Inaccessible,
    int SkippedFolders,
    TimeSpan Elapsed,
    bool UsedLastAccess,
    bool RootIsProtected,
    bool RootIsTemp);

public interface ICleanupScanner
{
    /// <summary>How this PC records last-access times (read from the registry once).</summary>
    LastAccessTracking LastAccessTracking { get; }

    /// <summary>Walks <paramref name="root"/> and returns cleanup suggestions. Reads metadata only; never opens or changes a file.</summary>
    Task<CleanupReport> ScanAsync(string root, CleanupOptions options, IProgress<CleanupScanProgress> progress, CancellationToken cancellationToken);

    /// <summary>The user's temp folder (%TEMP%), for the "Clean temp folder" shortcut.</summary>
    string UserTempFolder { get; }
}

/// <summary>
/// Finds files that look forgotten (not used for a long time), junk, and empty folders.
/// </summary>
/// <remarks>
/// <para>
/// "Last used" is the newest of the modified and created dates, plus the last-access date when Windows
/// records it and the user wants it. Since Windows 10 1803 last-access updates are often off (or only on
/// for small system drives), so the page tells the user which dates were used.
/// </para>
/// <para>
/// Safety: system and app folders (Windows, Program Files, ProgramData, AppData, on any drive), folders
/// that hold DLLs (installed apps and games), dot folders (.git, .gradle...), node_modules,
/// reparse points (junctions, symlinks) and online-only cloud files are never walked or suggested. Known
/// user folders (Desktop, Documents…) are never suggested as empty folders. A folder that holds a hidden
/// file is not empty. Nothing here deletes anything: removal is done by the caller through the Recycle Bin.
/// </para>
/// </remarks>
public sealed class CleanupScanner : ICleanupScanner
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const int MaxDepth = 64;

    private static readonly HashSet<string> SkippedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Config.Msi", "Recovery", "WindowsApps", "$WinREAgent",
        // App and system folders, also on other drives (D:\Program Files, D:\WpSystem for Store apps).
        "Program Files", "Program Files (x86)", "ProgramData", "WpSystem", "AppData",
        // Managed by package tools; removing part of them breaks the project.
        "node_modules",
    };

    private static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp" };
    private static readonly HashSet<string> PartialDownloadExtensions = new(StringComparer.OrdinalIgnoreCase) { ".crdownload", ".partial", ".part", ".download", ".opdownload" };
    private static readonly HashSet<string> DumpExtensions = new(StringComparer.OrdinalIgnoreCase) { ".dmp", ".mdmp", ".hdmp" };
    private static readonly HashSet<string> ThumbnailCacheNames = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db" };

    private readonly IAppLogger _log;
    private readonly HashSet<string> _protectedFolders;
    private readonly HashSet<string> _knownUserFolders;
    private readonly string[] _tempFolders;

    public CleanupScanner(IAppLogger log)
    {
        _log = log;
        LastAccessTracking = DetectLastAccessTracking();
        UserTempFolder = Normalize(Path.GetTempPath());

        _protectedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.Windows,
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.CommonApplicationData,
                     Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData,
                 })
        {
            AddPath(_protectedFolders, Environment.GetFolderPath(folder));
        }

        // %LocalAppData%\..\LocalLow sits next to Local and Roaming.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Path.GetDirectoryName(Normalize(local)) is { } appData)
        {
            AddPath(_protectedFolders, Path.Combine(appData, "LocalLow"));
        }

        _knownUserFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Enum.GetValues<Environment.SpecialFolder>())
        {
            AddPath(_knownUserFolders, Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify));
        }

        AddPath(_knownUserFolders, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

        var windowsTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        _tempFolders = [UserTempFolder, Normalize(windowsTemp)];
    }

    public LastAccessTracking LastAccessTracking { get; }

    public string UserTempFolder { get; }

    public Task<CleanupReport> ScanAsync(string root, CleanupOptions options, IProgress<CleanupScanProgress> progress, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(root, options, progress, cancellationToken), cancellationToken);

    private CleanupReport Scan(string root, CleanupOptions options, IProgress<CleanupScanProgress> progress, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var rootPath = Normalize(root);
        var useAccess = options.UseLastAccess && LastAccessTracking != LastAccessTracking.Disabled;
        var state = new ScanState(options, useAccess, progress, ct)
        {
            RootIsTemp = _tempFolders.Any(t => IsSameOrInside(rootPath, t)),
        };
        state.RootIsProtected = !state.RootIsTemp && _protectedFolders.Any(p => IsSameOrInside(rootPath, p));

        var rootInfo = new DirectoryInfo(rootPath);
        if (!rootInfo.Exists)
        {
            throw new DirectoryNotFoundException($"“{rootPath}” doesn’t exist any more.");
        }

        Walk(rootInfo, state, depth: 0, isRoot: true);
        ct.ThrowIfCancellationRequested();

        var items = new List<CleanupItem>();
        var totals = new List<CleanupKindTotal>();
        foreach (var kind in Enum.GetValues<CleanupKind>())
        {
            var bucket = state.Buckets[kind];
            var listed = new List<CleanupItem>(bucket.Count);
            while (bucket.TryDequeue(out var item, out _))
            {
                listed.Add(item);
            }

            listed.Reverse(); // the queue pops smallest first
            if (kind == CleanupKind.EmptyFolder)
            {
                listed.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.FullPath, b.FullPath));
            }

            items.AddRange(listed);
            totals.Add(new CleanupKindTotal(kind, state.Counts[kind], state.Bytes[kind], listed.Count));
        }

        stopwatch.Stop();
        _log.Info($"Cleanup scan of {rootPath}: {state.Files:N0} files, {state.Folders:N0} folders, "
            + $"{totals.Sum(t => t.Count):N0} suggestions ({totals.Sum(t => t.Bytes):N0} bytes), {stopwatch.Elapsed.TotalSeconds:0.0} s, lastAccess={useAccess}");

        return new CleanupReport(items, totals, state.Files, state.Folders, state.Inaccessible, state.Skipped, stopwatch.Elapsed, useAccess, state.RootIsProtected, state.RootIsTemp);
    }

    /// <summary>Walks one folder. Returns true when it (or anything below it) holds a file, or might.</summary>
    private bool Walk(DirectoryInfo folder, ScanState state, int depth, bool isRoot)
    {
        state.Token.ThrowIfCancellationRequested();
        state.Folders++;
        state.ReportMaybe(folder.FullName);

        List<FileSystemInfo> entries;
        try
        {
            entries = folder.EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            state.Inaccessible++;
            return true; // unknown content: never call it empty
        }

        // A folder with DLLs is an installed app or game (on any drive, not only Program Files). Its old
        // files are still in use by the app even when Windows never records it, so it is left out.
        // Not in a temp folder: there, DLLs are leftovers of installers, and Windows refuses to move
        // any that a running program still has loaded.
        if (!state.RootIsTemp && entries.Any(e => e is FileInfo f && f.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            if (!isRoot)
            {
                state.Skipped++;
                return true;
            }

            state.RootIsProtected = true; // the user picked an app folder: scan it, but warn
        }

        var hasContent = false;
        List<DirectoryInfo>? emptyChildren = null;
        try
        {
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo child)
                {
                    if (!ShouldWalk(child, state, depth))
                    {
                        hasContent = true;
                        continue;
                    }

                    if (Walk(child, state, depth + 1, isRoot: false))
                    {
                        hasContent = true;
                    }
                    else
                    {
                        (emptyChildren ??= []).Add(child);
                    }
                }
                else if (entry is FileInfo file)
                {
                    hasContent = true;
                    state.Files++;
                    ConsiderFile(file, state);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The folder vanished or became unreadable half way through.
            state.Inaccessible++;
            _log.Warn($"Cleanup scan could not finish reading {folder.FullName}: {ex.Message}");
            return true;
        }

        // A folder whose whole subtree is empty is reported by its parent (so only the topmost
        // empty folder is listed); a folder with content reports its empty children itself.
        if (emptyChildren is not null && (hasContent || isRoot))
        {
            foreach (var empty in emptyChildren)
            {
                AddEmptyFolder(empty, state);
            }
        }

        if (!hasContent && !isRoot && _knownUserFolders.Contains(Normalize(folder.FullName)))
        {
            // Never suggest Desktop, Documents, Music... as empty. Returning "has content" also keeps
            // every parent of a known folder off the list; its own empty children are listed instead.
            foreach (var empty in emptyChildren ?? [])
            {
                AddEmptyFolder(empty, state);
            }

            return true;
        }

        return hasContent;
    }

    private bool ShouldWalk(DirectoryInfo child, ScanState state, int depth)
    {
        FileAttributes attributes;
        try
        {
            attributes = child.Attributes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.Inaccessible++;
            return false;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0
            || (attributes & FileAttributes.System) != 0
            || ((attributes & FileAttributes.Hidden) != 0 && !state.Options.IncludeHidden)
            || depth + 1 > MaxDepth)
        {
            return false;
        }

        // Dot folders (.git, .gradle, .vscode, .cache...) belong to tools and version control.
        if (child.Name.StartsWith('.') || SkippedFolderNames.Contains(child.Name) || _protectedFolders.Contains(Normalize(child.FullName)))
        {
            state.Skipped++;
            return false;
        }

        return true;
    }

    private void AddEmptyFolder(DirectoryInfo folder, ScanState state)
    {
        if (_knownUserFolders.Contains(Normalize(folder.FullName)))
        {
            return;
        }

        DateTimeOffset modified;
        try
        {
            modified = folder.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        state.Add(new CleanupItem(folder.Name, folder.FullName, true, 0, modified, modified, CleanupKind.EmptyFolder, "Empty folder (no files inside)", FileCategory.Folder), priority: 0);
    }

    private static void ConsiderFile(FileInfo file, ScanState state)
    {
        FileAttributes attributes;
        DateTime modifiedUtc, createdUtc, accessedUtc;
        long length;
        try
        {
            attributes = file.Attributes;
            modifiedUtc = file.LastWriteTimeUtc;
            createdUtc = file.CreationTimeUtc;
            accessedUtc = file.LastAccessTimeUtc;
            length = file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        // Online-only cloud files take no space on this PC, and touching them could download them.
        if ((attributes & (RecallOnOpen | RecallOnDataAccess | FileAttributes.Offline)) != 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var lastUsed = Max(modifiedUtc, createdUtc);
        if (state.UseLastAccess)
        {
            lastUsed = Max(lastUsed, accessedUtc);
        }

        if (lastUsed > now)
        {
            lastUsed = now; // a date in the future (bad clock, odd archive) is treated as "just now"
        }

        var age = now - lastUsed;
        var (category, _) = FileTypeRegistry.Describe(file.Extension);
        var isHidden = (attributes & FileAttributes.Hidden) != 0;
        var isSystem = (attributes & FileAttributes.System) != 0;

        var junkReason = JunkReason(file, length)
            ?? (state.RootIsTemp && !isSystem && (!isHidden || state.Options.IncludeHidden) ? "In a temp folder" : null);
        if (junkReason is not null)
        {
            // Well-known junk (Thumbs.db is hidden + system) is suggested even when hidden items are off;
            // other files in a temp folder follow the usual hidden / system rules.
            if (age >= state.Options.JunkMinAge)
            {
                state.Add(new CleanupItem(file.Name, file.FullName, false, length, lastUsed, modifiedUtc, CleanupKind.Junk, junkReason, category), length);
            }

            return;
        }

        if (isSystem || (isHidden && !state.Options.IncludeHidden) || length == 0)
        {
            return; // system files are never suggested; empty files free nothing
        }

        if (age.TotalDays < state.Options.UnusedDays)
        {
            return;
        }

        var reason = $"Not used for {Format.Age(age)}";
        var kind = length >= state.Options.LargeFileBytes ? CleanupKind.LargeOld : CleanupKind.Unused;
        state.Add(new CleanupItem(file.Name, file.FullName, false, length, lastUsed, modifiedUtc, kind, reason, category), length);
    }

    /// <summary>Null when the file is not junk, otherwise a short reason shown to the user.</summary>
    private static string? JunkReason(FileInfo file, long length)
    {
        var name = file.Name;
        var extension = file.Extension;
        if (ThumbnailCacheNames.Contains(name))
        {
            return "Windows thumbnail cache (rebuilt automatically)";
        }

        if (string.Equals(name, ".DS_Store", StringComparison.Ordinal) || (name.StartsWith("._", StringComparison.Ordinal) && length <= 4096))
        {
            return "macOS folder metadata, not used by Windows";
        }

        if (name.StartsWith("~$", StringComparison.Ordinal))
        {
            return "Office owner file left behind by a closed document";
        }

        if (TempExtensions.Contains(extension))
        {
            return "Temporary file";
        }

        if (PartialDownloadExtensions.Contains(extension))
        {
            return "Unfinished download";
        }

        if (DumpExtensions.Contains(extension))
        {
            return "Crash dump";
        }

        return null;
    }

    /// <summary>Reads NtfsDisableLastAccessUpdate: the low bit set means "do not update last access".</summary>
    private LastAccessTracking DetectLastAccessTracking()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            if (key?.GetValue("NtfsDisableLastAccessUpdate") is int value)
            {
                return (unchecked((uint)value) & 1) == 1 ? LastAccessTracking.Disabled : LastAccessTracking.Enabled;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not read the last-access setting: {ex.Message}");
        }

        return LastAccessTracking.Unknown;
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static void AddPath(HashSet<string> set, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            set.Add(Normalize(path));
        }
    }

    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length > 3 ? full.TrimEnd('\\', '/') : full;
    }

    private static bool IsSameOrInside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder.EndsWith('\\') ? folder : folder + "\\", StringComparison.OrdinalIgnoreCase);

    private sealed class ScanState(CleanupOptions options, bool useLastAccess, IProgress<CleanupScanProgress> progress, CancellationToken token)
    {
        private readonly Stopwatch _sinceReport = Stopwatch.StartNew();

        public CleanupOptions Options { get; } = options;
        public bool UseLastAccess { get; } = useLastAccess;
        public CancellationToken Token { get; } = token;
        public bool RootIsTemp { get; init; }
        public bool RootIsProtected { get; set; }
        public int Files { get; set; }
        public int Folders { get; set; }
        public int Inaccessible { get; set; }
        public int Skipped { get; set; }

        public Dictionary<CleanupKind, PriorityQueue<CleanupItem, long>> Buckets { get; } =
            Enum.GetValues<CleanupKind>().ToDictionary(k => k, _ => new PriorityQueue<CleanupItem, long>());

        public Dictionary<CleanupKind, int> Counts { get; } = Enum.GetValues<CleanupKind>().ToDictionary(k => k, _ => 0);
        public Dictionary<CleanupKind, long> Bytes { get; } = Enum.GetValues<CleanupKind>().ToDictionary(k => k, _ => 0L);

        private int _found;
        private long _foundBytes;

        /// <summary>Counts every item; keeps only the largest <see cref="CleanupOptions.MaxItemsPerKind"/> per kind for the list.</summary>
        public void Add(CleanupItem item, long priority)
        {
            Counts[item.Kind]++;
            Bytes[item.Kind] += item.Bytes;
            _found++;
            _foundBytes += item.Bytes;

            var bucket = Buckets[item.Kind];
            if (bucket.Count < Options.MaxItemsPerKind)
            {
                bucket.Enqueue(item, priority);
            }
            else if (bucket.TryPeek(out _, out var smallest) && priority > smallest)
            {
                bucket.DequeueEnqueue(item, priority);
            }
        }

        public void ReportMaybe(string folder)
        {
            if (_sinceReport.ElapsedMilliseconds < 150)
            {
                return;
            }

            _sinceReport.Restart();
            progress.Report(new CleanupScanProgress(Files, Folders, _found, _foundBytes, folder));
        }
    }
}
