using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace NexusExplorer.Services.Search;

/// <summary>Files with identical content (same size and same SHA-256).</summary>
public sealed record DuplicateGroup(long SizeBytes, string Hash, IReadOnlyList<FileItem> Files)
{
    /// <summary>Space freed by keeping one copy and deleting the others.</summary>
    public long ReclaimableBytes => SizeBytes * (Files.Count - 1);
}

public enum DuplicateScanStage
{
    Listing,
    QuickCompare,
    FullCompare,
    Done,
}

public sealed record DuplicateScanProgress(DuplicateScanStage Stage, int FilesListed, int Compared, int ToCompare, string? CurrentPath);

public interface IDuplicateFinder
{
    /// <summary>
    /// Finds duplicate files under <paramref name="root"/>. Online-only cloud files and files smaller
    /// than <paramref name="minSizeBytes"/> are skipped. Groups come back largest reclaimable first.
    /// </summary>
    Task<IReadOnlyList<DuplicateGroup>> FindAsync(string root, bool includeHidden, long minSizeBytes, IProgress<DuplicateScanProgress> progress, CancellationToken cancellationToken);
}

/// <summary>
/// Three passes, each cheaper than the next is expensive: group by size (free, from the directory
/// listing), then by a hash of the first and last 64 KB, then by a full SHA-256 of what is left.
/// Most files are ruled out before a single full read.
/// </summary>
public sealed class DuplicateFinder(IAppLogger log) : IDuplicateFinder
{
    private const int EdgeBytes = 64 * 1024;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    public Task<IReadOnlyList<DuplicateGroup>> FindAsync(string root, bool includeHidden, long minSizeBytes, IProgress<DuplicateScanProgress> progress, CancellationToken cancellationToken) =>
        Task.Run(() => Find(root, includeHidden, Math.Max(1, minSizeBytes), progress, cancellationToken), cancellationToken);

    private IReadOnlyList<DuplicateGroup> Find(string root, bool includeHidden, long minSize, IProgress<DuplicateScanProgress> progress, CancellationToken ct)
    {
        // 1. List every file once and bucket by size.
        var bySize = new Dictionary<long, List<FileInfo>>();
        var listed = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = (includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System) | FileAttributes.ReparsePoint | FileAttributes.Offline,
            MaxRecursionDepth = 64,
        };

        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (++listed % 500 == 0)
            {
                progress.Report(new(DuplicateScanStage.Listing, listed, 0, 0, file.DirectoryName));
            }

            // Cloud placeholders would be downloaded by reading them.
            if ((file.Attributes & (RecallOnOpen | RecallOnDataAccess)) != 0 || file.Length < minSize)
            {
                continue;
            }

            if (!bySize.TryGetValue(file.Length, out var bucket))
            {
                bySize[file.Length] = bucket = [];
            }

            bucket.Add(file);
        }

        var candidates = bySize.Values.Where(b => b.Count > 1).SelectMany(b => b).ToList();
        progress.Report(new(DuplicateScanStage.QuickCompare, listed, 0, candidates.Count, null));

        // 2. Quick hash of the first and last 64 KB. For files up to 128 KB this is the whole file.
        var compared = 0;
        var quick = HashAll(candidates, QuickHash, () =>
        {
            var done = Interlocked.Increment(ref compared);
            if (done % 50 == 0)
            {
                progress.Report(new(DuplicateScanStage.QuickCompare, listed, done, candidates.Count, null));
            }
        }, ct);

        var groups = new List<DuplicateGroup>();
        var needFull = new List<List<FileInfo>>();
        foreach (var group in quick.GroupBy(q => (q.File.Length, q.Hash)).Where(g => g.Count() > 1))
        {
            var files = group.Select(g => g.File).ToList();
            if (group.Key.Length <= 2 * EdgeBytes)
            {
                groups.Add(ToGroup(group.Key.Length, group.Key.Hash, files));
            }
            else
            {
                needFull.Add(files);
            }
        }

        // 3. Full SHA-256 only for big files that still look identical.
        var fullCandidates = needFull.SelectMany(f => f).ToList();
        compared = 0;
        progress.Report(new(DuplicateScanStage.FullCompare, listed, 0, fullCandidates.Count, null));
        var full = HashAll(fullCandidates, FullHash, () =>
        {
            var done = Interlocked.Increment(ref compared);
            progress.Report(new(DuplicateScanStage.FullCompare, listed, done, fullCandidates.Count, null));
        }, ct);

        foreach (var group in full.GroupBy(q => (q.File.Length, q.Hash)).Where(g => g.Count() > 1))
        {
            groups.Add(ToGroup(group.Key.Length, group.Key.Hash, group.Select(g => g.File).ToList()));
        }

        progress.Report(new(DuplicateScanStage.Done, listed, compared, fullCandidates.Count, null));
        return groups.OrderByDescending(g => g.ReclaimableBytes).ThenBy(g => g.Files[0].Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private List<(FileInfo File, string Hash)> HashAll(List<FileInfo> files, Func<FileInfo, CancellationToken, string?> hash, Action onEach, CancellationToken ct)
    {
        var results = new ConcurrentBag<(FileInfo, string)>();
        // Two readers at a time: enough to overlap I/O on an SSD without thrashing a spinning disk.
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, file =>
        {
            if (hash(file, ct) is { } value)
            {
                results.Add((file, value));
            }

            onEach();
        });
        return [.. results];
    }

    private string? QuickHash(FileInfo file, CancellationToken ct)
    {
        try
        {
            using var stream = Open(file.FullName);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[EdgeBytes];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            sha.AppendData(buffer, 0, read);
            if (stream.Length > 2 * EdgeBytes)
            {
                stream.Seek(-EdgeBytes, SeekOrigin.End);
                read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                sha.AppendData(buffer, 0, read);
            }
            else if (stream.Length > EdgeBytes)
            {
                read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                sha.AppendData(buffer, 0, read);
            }

            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Duplicate scan skipped {file.FullName}: {ex.Message}");
            return null;
        }
    }

    private string? FullHash(FileInfo file, CancellationToken ct)
    {
        try
        {
            using var stream = Open(file.FullName);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
            }

            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Duplicate scan skipped {file.FullName}: {ex.Message}");
            return null;
        }
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

    private static DuplicateGroup ToGroup(long size, string hash, List<FileInfo> files) => new(
        size,
        hash,
        files.OrderBy(f => f.LastWriteTimeUtc)
            .Select(f => PhysicalFolderContentProvider.CreateFile(f, f.Attributes, (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0))
            .ToList());
}
