using System.Diagnostics;
using System.Security.Cryptography;
using NexusExplorer.Services.Search;

namespace NexusExplorer.Services.Transfers;

/// <summary>The job cannot go on right now (drive gone, app closing). The job keeps its progress and can be retried.</summary>
public sealed class TransferInterruptedException(string message) : Exception(message);

/// <summary>
/// Runs one transfer on the calling (worker) thread: lists the items, then copies or moves them one
/// file at a time. Files are written as "name.nexuspart" and renamed only once complete (and verified,
/// if asked), so a cut-off copy never leaves a half file under the real name. Existing items are
/// never overwritten without an answer from the user; replaced items go to the Recycle Bin.
/// </summary>
public sealed class TransferEngine(IFileCopier copier, IRecycleBin recycleBin, IAppLogger log)
{
    public const string PartSuffix = ".nexuspart";

    private static readonly EnumerationOptions ListOptions = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    private sealed record PlanItem(string Source, string Destination, bool IsFolder, long Size, bool Rename);

    /// <summary>Per-run state.</summary>
    private sealed class Run(TransferJob job, Action<ConflictRequest> askUser, Action<TransferJob> checkpoint)
    {
        public TransferJob Job { get; } = job;
        public Action<ConflictRequest> AskUser { get; } = askUser;
        public Action<TransferJob> Checkpoint { get; } = checkpoint;
        public Dictionary<string, string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SkippedFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ConflictResolution? ApplyToAll { get; set; }
        public int ConflictsLeft { get; set; }
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public long SpeedBytes { get; set; }
        public TimeSpan SpeedTime { get; set; }
        public TimeSpan LastCheckpoint { get; set; }
    }

    /// <summary>
    /// Runs <paramref name="job"/> to the end. Returns normally when every item was handled (see
    /// <see cref="TransferJob.Errors"/> for the ones that failed); throws <see cref="OperationCanceledException"/>
    /// when cancelled and <see cref="TransferInterruptedException"/> when the job has to stop for now.
    /// </summary>
    public void Execute(TransferJob job, Action<ConflictRequest> askUser, Action<TransferJob> checkpoint)
    {
        var ct = job.Cancellation.Token;
        var run = new Run(job, askUser, checkpoint);

        job.State = TransferState.Scanning;
        var plan = BuildPlan(run, ct);
        job.FilesTotal = plan.Count(p => !p.IsFolder || p.Rename);
        job.BytesTotal = plan.Sum(p => p.Size);
        run.ConflictsLeft = plan.Count(p => !p.IsFolder && Exists(p.Destination));
        job.State = TransferState.Running;
        checkpoint(job);

        foreach (var item in plan)
        {
            ct.ThrowIfCancellationRequested();
            WaitWhilePaused(job, ct);
            if (IsUnderSkippedFolder(run, item.Destination))
            {
                if (!item.IsFolder)
                {
                    job.FilesSkipped++;
                    job.AddBytes(item.Size);
                }

                continue;
            }

            job.CurrentItem = item.Source;
            if (item.IsFolder && !item.Rename)
            {
                PrepareFolder(run, item);
            }
            else
            {
                TransferWithRetry(run, item, ct);
            }
        }

        if (job.Kind == TransferKind.Move)
        {
            RemoveEmptySourceFolders(plan);
        }

        job.CurrentItem = null;
        job.TempPath = null;
        checkpoint(job);
    }

    // ----- Planning ------------------------------------------------------------------------------

    private List<PlanItem> BuildPlan(Run run, CancellationToken ct)
    {
        var job = run.Job;
        var destination = Path.TrimEndingDirectorySeparator(job.Destination);
        if (!Directory.Exists(destination))
        {
            if (!RootExists(destination))
            {
                throw new TransferInterruptedException($"The destination drive {Path.GetPathRoot(destination)} is not available.");
            }

            throw new DirectoryNotFoundException($"The destination folder “{destination}” no longer exists.");
        }

        var plan = new List<PlanItem>();
        foreach (var raw in job.Sources)
        {
            ct.ThrowIfCancellationRequested();
            var source = Path.TrimEndingDirectorySeparator(raw);
            var isFolder = Directory.Exists(source);
            if (!isFolder && !File.Exists(source))
            {
                job.AddError(new TransferError(source, RootExists(source) ? "It no longer exists." : "Its drive is not available."));
                continue;
            }

            var name = Path.GetFileName(source);
            if (string.IsNullOrEmpty(name))
            {
                name = $"Drive {source.TrimEnd('\\', ':')}";
            }

            if (isFolder && SearchScope.IsSameOrInside(destination, source))
            {
                job.AddError(new TransferError(source, $"“{name}” can’t be put inside itself."));
                continue;
            }

            var sameFolder = string.Equals(Path.GetDirectoryName(source), destination, StringComparison.OrdinalIgnoreCase);
            if (sameFolder && job.Kind == TransferKind.Move)
            {
                continue; // already there
            }

            var target = sameFolder ? CopyName(destination, name, isFolder) : Path.Combine(destination, name);
            var rename = job.Kind == TransferKind.Move && SameVolume(source, destination);
            if (!isFolder)
            {
                plan.Add(new PlanItem(source, target, false, SafeLength(source), rename));
            }
            else if (rename && !Exists(target))
            {
                // Same drive: one rename moves the whole folder, links and all, instantly.
                plan.Add(new PlanItem(source, target, true, 0, true));
            }
            else
            {
                AddTree(run, source, target, rename, plan, ct);
            }
        }

        return plan;
    }

    private void AddTree(Run run, string sourceRoot, string targetRoot, bool rename, List<PlanItem> plan, CancellationToken ct)
    {
        plan.Add(new PlanItem(sourceRoot, targetRoot, true, 0, false));
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((sourceRoot, targetRoot));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (source, target) = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = [.. new DirectoryInfo(source).EnumerateFileSystemInfos("*", ListOptions)];
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                run.Job.AddError(new TransferError(source, $"Its contents could not be read: {ex.Message}", ex is UnauthorizedAccessException));
                continue;
            }

            foreach (var entry in entries)
            {
                var destination = Path.Combine(target, entry.Name);
                if (entry.LinkTarget is not null)
                {
                    // Symbolic links and junctions are not followed: copying through them can duplicate
                    // whole drives or loop forever. Cloud placeholders (OneDrive) have no link target and are copied.
                    run.Job.AddError(new TransferError(entry.FullName, "It is a link (junction or symbolic link) and was not copied. Recreate it at the destination if you need it."));
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    plan.Add(new PlanItem(entry.FullName, destination, true, 0, false));
                    pending.Push((entry.FullName, destination));
                }
                else if (entry is FileInfo file)
                {
                    plan.Add(new PlanItem(file.FullName, destination, false, file.Length, rename));
                }
            }
        }
    }

    // ----- Folders -------------------------------------------------------------------------------

    private void PrepareFolder(Run run, PlanItem item)
    {
        var job = run.Job;
        var actual = Resolve(run, item.Destination);
        try
        {
            if (Directory.Exists(actual))
            {
                run.Folders[item.Destination] = actual; // merge into the existing folder
                return;
            }

            if (File.Exists(actual))
            {
                // A file has the folder's name: it can't be replaced by a folder, only skipped or kept beside.
                var answer = Ask(run, BuildConflict(item.Source, actual, sourceIsFolder: true));
                if (answer.Choice != ConflictChoice.KeepBoth)
                {
                    run.SkippedFolders.Add(item.Destination);
                    return;
                }

                actual = UniqueName(actual, isFolder: true);
            }

            Directory.CreateDirectory(actual);
            run.Folders[item.Destination] = actual;
            job.AddResult(new TransferItemResult(TransferItemAction.FolderCreated, item.Source, actual));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThrowIfInterrupted(ex, item.Source, actual);
            run.SkippedFolders.Add(item.Destination);
            job.AddError(new TransferError(item.Source, $"The folder could not be created at the destination: {ex.Message}", ex is UnauthorizedAccessException || Win32Code(ex) == 5));
        }
    }

    // ----- Files ---------------------------------------------------------------------------------

    private void TransferWithRetry(Run run, PlanItem item, CancellationToken ct)
    {
        var job = run.Job;
        while (true)
        {
            long copied = 0;
            try
            {
                TransferItem(run, item, ct, bytes => copied = bytes);
                return;
            }
            catch (OperationCanceledException)
            {
                job.AddBytes(-copied);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                job.AddBytes(-copied);
                var code = Win32Code(ex);
                if (code is 112 or 39)
                {
                    // Destination full: wait for the user to free space, then copy this file again.
                    log.Warn($"Transfer {job.Id}: destination full at {item.Destination}.");
                    job.Message = $"The destination drive is full. Free up space on {Path.GetPathRoot(job.Destination)}, then resume.";
                    job.RunGate.Reset();
                    WaitWhilePaused(job, ct);
                    job.Message = null;
                    continue;
                }

                ThrowIfInterrupted(ex, item.Source, item.Destination);
                job.FilesSkipped++;
                job.AddBytes(item.Size);
                job.AddError(new TransferError(item.Source, Describe(ex), code == 5 || ex is UnauthorizedAccessException));
                return;
            }
        }
    }

    private void TransferItem(Run run, PlanItem item, CancellationToken ct, Action<long> reportCopied)
    {
        var job = run.Job;
        var actual = Resolve(run, item.Destination);
        var replace = false;

        if (job.IsResume && !item.IsFolder && AlreadyTransferred(job, item.Source, actual, ct))
        {
            // Done by the earlier, interrupted run. A move still has to remove the original.
            if (job.Kind == TransferKind.Move && !item.Rename)
            {
                ClearReadOnly(item.Source);
                File.Delete(item.Source);
            }

            job.AddBytes(item.Size);
            job.FilesDone++;
            return;
        }

        if (Exists(actual))
        {
            var conflict = BuildConflict(item.Source, actual, item.IsFolder);
            var answer = Ask(run, conflict);
            switch (answer.Choice)
            {
                case ConflictChoice.Skip:
                    job.FilesSkipped++;
                    job.AddBytes(item.Size);
                    return;
                case ConflictChoice.KeepBoth:
                    actual = UniqueName(actual, item.IsFolder);
                    break;
                case ConflictChoice.Replace when conflict.CanReplace:
                    replace = true;
                    break;
                default:
                    job.FilesSkipped++;
                    job.AddBytes(item.Size);
                    return;
            }
        }

        if (item.Rename)
        {
            // Same drive: a rename, no data is copied.
            if (replace && !TryRecycleExisting(job, item.Source, actual))
            {
                job.AddBytes(item.Size);
                return;
            }

            if (item.IsFolder)
            {
                Directory.Move(item.Source, actual);
            }
            else
            {
                File.Move(item.Source, actual, overwrite: false);
            }

            job.AddBytes(item.Size);
            job.FilesDone++;
            job.AddResult(new TransferItemResult(TransferItemAction.Moved, item.Source, actual, replace));
            return;
        }

        var temp = TempName(actual);
        job.TempPath = temp;
        run.Checkpoint(job);
        long copied = 0;
        try
        {
            copier.Copy(item.Source, temp, transferred =>
            {
                job.AddBytes(transferred - copied);
                copied = transferred;
                reportCopied(copied);
                UpdateSpeed(run);
                WaitWhilePaused(job, ct);
            }, ct);

            // Files whose size changed while listing still count correctly.
            if (copied != item.Size)
            {
                job.BytesTotal += copied - item.Size;
            }

            if (job.Options.Verify && !SameContent(item.Source, temp, ct))
            {
                throw new TransferIOException(-1, "Verification failed: the copy does not match the original. The copy was removed; the original is untouched.");
            }

            if (replace && !TryRecycleExisting(job, item.Source, actual))
            {
                TryDelete(temp);
                job.FilesSkipped++;
                return;
            }

            try
            {
                File.Move(temp, actual, overwrite: false);
            }
            catch (IOException) when (Exists(actual))
            {
                // Something created the same name during the copy. Never overwrite it: keep both.
                actual = UniqueName(actual, isFolder: false);
                File.Move(temp, actual, overwrite: false);
                job.AddError(new TransferError(item.Source, $"An item with the same name appeared during the copy, so this one was saved as “{Path.GetFileName(actual)}”."));
            }
        }
        catch
        {
            TryDelete(temp);
            job.TempPath = null;
            throw;
        }

        job.TempPath = null;
        reportCopied(0); // the bytes are now final, not "in flight"

        if (job.Kind == TransferKind.Move)
        {
            try
            {
                ClearReadOnly(item.Source);
                File.Delete(item.Source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                job.AddError(new TransferError(item.Source, $"Copied, but the original could not be removed: {ex.Message}"));
                job.FilesDone++;
                job.AddResult(new TransferItemResult(TransferItemAction.Copied, item.Source, actual, replace));
                return;
            }
        }

        job.FilesDone++;
        job.AddResult(new TransferItemResult(job.Kind == TransferKind.Move ? TransferItemAction.Moved : TransferItemAction.Copied, item.Source, actual, replace));
    }

    private bool TryRecycleExisting(TransferJob job, string source, string existing)
    {
        var error = recycleBin.Recycle(existing);
        if (error is null)
        {
            return true;
        }

        job.AddError(new TransferError(source, $"Not replaced, because the existing item could not go to the Recycle Bin: {error}"));
        return false;
    }

    // ----- Conflicts -----------------------------------------------------------------------------

    private static ConflictResolution Ask(Run run, TransferConflict conflict)
    {
        var job = run.Job;
        if (run.ApplyToAll is { } all && (all.Choice != ConflictChoice.Replace || conflict.CanReplace))
        {
            run.ConflictsLeft = Math.Max(0, run.ConflictsLeft - 1);
            return all;
        }

        var request = new ConflictRequest(job, conflict, Math.Max(1, run.ConflictsLeft));
        var previous = job.State;
        job.PendingConflict = request;
        job.State = TransferState.WaitingForAnswer;
        run.AskUser(request);
        try
        {
            request.Answered.Wait(job.Cancellation.Token);
        }
        finally
        {
            job.PendingConflict = null;
            job.State = previous == TransferState.WaitingForAnswer ? TransferState.Running : previous;
        }

        var answer = request.Answered.Result;
        run.ConflictsLeft = Math.Max(0, run.ConflictsLeft - 1);
        if (answer.Choice == ConflictChoice.CancelTransfer)
        {
            job.Cancellation.Cancel();
            job.Cancellation.Token.ThrowIfCancellationRequested();
        }

        if (answer.ApplyToAll)
        {
            run.ApplyToAll = answer;
        }

        return answer;
    }

    private static TransferConflict BuildConflict(string source, string destination, bool sourceIsFolder)
    {
        var destinationIsFolder = Directory.Exists(destination);
        FileSystemInfo src = sourceIsFolder ? new DirectoryInfo(source) : new FileInfo(source);
        FileSystemInfo dst = destinationIsFolder ? new DirectoryInfo(destination) : new FileInfo(destination);
        return new TransferConflict(
            source,
            destination,
            sourceIsFolder,
            destinationIsFolder,
            src is FileInfo sf && sf.Exists ? sf.Length : 0,
            src.Exists ? src.LastWriteTime : default,
            dst is FileInfo df && df.Exists ? df.Length : 0,
            dst.Exists ? dst.LastWriteTime : default,
            CanReplace: !sourceIsFolder && !destinationIsFolder);
    }

    // ----- Pause, speed, verification ------------------------------------------------------------

    private static void WaitWhilePaused(TransferJob job, CancellationToken ct)
    {
        if (job.RunGate.IsSet)
        {
            return;
        }

        var previous = job.State;
        job.State = TransferState.Paused;
        job.BytesPerSecond = 0;
        job.RunGate.Wait(ct);
        job.State = previous is TransferState.Paused ? TransferState.Running : previous;
    }

    private static void UpdateSpeed(Run run)
    {
        var now = run.Clock.Elapsed;
        var window = now - run.SpeedTime;
        if (window < TimeSpan.FromMilliseconds(500))
        {
            return;
        }

        var done = run.Job.BytesDone;
        var instant = (done - run.SpeedBytes) / window.TotalSeconds;
        var old = run.Job.BytesPerSecond;
        run.Job.BytesPerSecond = old <= 0 ? instant : (old * 0.7) + (instant * 0.3);
        run.SpeedBytes = done;
        run.SpeedTime = now;

        if (now - run.LastCheckpoint > TimeSpan.FromSeconds(5))
        {
            run.LastCheckpoint = now;
            run.Checkpoint(run.Job);
        }
    }

    /// <summary>Compares two files by SHA-256.</summary>
    public static bool SameContent(string first, string second, CancellationToken ct)
    {
        return Hash(first, ct).AsSpan().SequenceEqual(Hash(second, ct));

        static byte[] Hash(string path, CancellationToken ct)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 20];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }

            return hash.GetHashAndReset();
        }
    }

    // ----- Clean-up after a move -----------------------------------------------------------------

    private void RemoveEmptySourceFolders(List<PlanItem> plan)
    {
        // Deepest first. Folders that still hold skipped or failed items stay where they are.
        foreach (var folder in plan.Where(p => p.IsFolder && !p.Rename).Select(p => p.Source).OrderByDescending(p => p.Length))
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"Moved folder {folder} could not be removed: {ex.Message}");
            }
        }
    }

    // ----- Helpers -------------------------------------------------------------------------------

    private static bool IsUnderSkippedFolder(Run run, string destination)
    {
        if (run.SkippedFolders.Count == 0)
        {
            return false;
        }

        for (var parent = Path.GetDirectoryName(destination); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (run.SkippedFolders.Contains(parent))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Where a planned destination really goes, after folders were renamed to keep both.</summary>
    private static string Resolve(Run run, string planned)
    {
        var parent = Path.GetDirectoryName(planned);
        return parent is not null && run.Folders.TryGetValue(parent, out var actualParent)
            ? Path.Combine(actualParent, Path.GetFileName(planned))
            : planned;
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// After an interruption, files the earlier run finished are recognised and not asked about again:
    /// same size and same last-write time (CopyFileEx keeps it). Before a move deletes an original,
    /// the contents are compared too.
    /// </summary>
    private static bool AlreadyTransferred(TransferJob job, string source, string destination, CancellationToken ct)
    {
        try
        {
            var src = new FileInfo(source);
            var dst = new FileInfo(destination);
            if (!src.Exists || !dst.Exists || src.Length != dst.Length || src.LastWriteTimeUtc != dst.LastWriteTimeUtc)
            {
                return false;
            }

            return job.Kind == TransferKind.Copy || SameContent(source, destination, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>"report.docx" → "report (2).docx", the first name not taken.</summary>
    public static string UniqueName(string path, bool isFolder)
    {
        var folder = Path.GetDirectoryName(path)!;
        var stem = isFolder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        var extension = isFolder ? string.Empty : Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({i}){extension}");
            if (!Exists(candidate) && !File.Exists(candidate + PartSuffix))
            {
                return candidate;
            }
        }
    }

    /// <summary>Copy into the same folder, like Explorer: "report - Copy.docx", "report - Copy (2).docx".</summary>
    public static string CopyName(string folder, string name, bool isFolder)
    {
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? string.Empty : Path.GetExtension(name);
        var candidate = Path.Combine(folder, $"{stem} - Copy{extension}");
        for (var i = 2; Exists(candidate); i++)
        {
            candidate = Path.Combine(folder, $"{stem} - Copy ({i}){extension}");
        }

        return candidate;
    }

    private static string TempName(string destination)
    {
        var temp = destination + PartSuffix;
        return Exists(temp) ? $"{destination}.{Guid.NewGuid().ToString("N")[..8]}{PartSuffix}" : temp;
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static bool RootExists(string path) => Path.GetPathRoot(path) is { Length: > 0 } root && Directory.Exists(root);

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>Windows error code inside an IOException (0 when there is none).</summary>
    public static int Win32Code(Exception ex) => ex switch
    {
        TransferIOException t => t.Code,
        _ when ((uint)ex.HResult >> 16) == 0x8007 => ex.HResult & 0xFFFF,
        _ => 0,
    };

    /// <summary>Drive unplugged, network share gone: stop the job (it can be retried) instead of failing file by file.</summary>
    private static void ThrowIfInterrupted(Exception ex, string source, string destination)
    {
        var code = Win32Code(ex);
        var gone = code is 21 or 51 or 53 or 55 or 59 or 64 or 67 or 1167;
        if (gone || !RootExists(source) || !RootExists(destination))
        {
            var which = !RootExists(destination) ? Path.GetPathRoot(destination) : Path.GetPathRoot(source);
            throw new TransferInterruptedException($"The drive {which} was disconnected or stopped responding. Reconnect it, then retry.");
        }
    }

    private static string Describe(Exception ex) => Win32Code(ex) switch
    {
        5 => "Access denied. You may need administrator permission for this location.",
        32 or 33 => "It is open in another program.",
        206 => "The path is too long for the destination.",
        _ => ex.Message,
    };

    private static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                ClearReadOnly(path);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the start-up clean-up.
        }
    }
}
