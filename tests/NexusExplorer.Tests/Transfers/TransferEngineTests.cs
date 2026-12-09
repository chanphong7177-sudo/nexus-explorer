namespace NexusExplorer.Tests.Transfers;

/// <summary>Copier for tests: copies with File.Copy, and can fail, corrupt or wait on chosen files.</summary>
internal sealed class TestCopier : IFileCopier
{
    public Func<string, Exception?>? FailWith { get; set; }
    public Func<string, bool>? Corrupt { get; set; }
    public ManualResetEventSlim? Block { get; set; }
    public ManualResetEventSlim Started { get; } = new();
    public int Calls;

    public void Copy(string source, string destination, Action<long> onProgress, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        cancellationToken.ThrowIfCancellationRequested();
        if (FailWith?.Invoke(source) is { } error)
        {
            throw error;
        }

        File.Copy(source, destination, overwrite: false);
        File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source));
        if (Corrupt?.Invoke(source) == true)
        {
            File.AppendAllText(destination, "x");
        }

        Started.Set();
        if (Block is { } block)
        {
            block.Wait(cancellationToken);
        }

        onProgress(new FileInfo(destination).Length);
    }
}

/// <summary>Recycle Bin for tests: moves the item into a "bin" folder inside the test folder.</summary>
internal sealed class TestRecycleBin(string binFolder) : IRecycleBin
{
    public List<string> Recycled { get; } = [];
    public bool Refuse { get; set; }

    public string? Recycle(string path)
    {
        if (Refuse)
        {
            return "You chose to keep the existing item.";
        }

        Directory.CreateDirectory(binFolder);
        var target = Path.Combine(binFolder, Guid.NewGuid().ToString("N") + "_" + Path.GetFileName(path));
        if (Directory.Exists(path))
        {
            Directory.Move(path, target);
        }
        else
        {
            File.Move(path, target);
        }

        Recycled.Add(path);
        return null;
    }
}

public sealed class TransferEngineTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly TestLogger _log = new();
    private readonly TestCopier _copier = new();
    private readonly TestRecycleBin _bin;
    private readonly TransferEngine _engine;

    public TransferEngineTests()
    {
        _bin = new TestRecycleBin(_temp.Combine("bin"));
        _engine = new TransferEngine(_copier, _bin, _log);
    }

    public void Dispose() => _temp.Dispose();

    private TransferJob Job(TransferKind kind, string destination, params string[] sources) =>
        new(1, kind, sources, destination, new TransferOptions(), DateTimeOffset.Now);

    private int _asked;

    private void Run(TransferJob job, ConflictChoice answer = ConflictChoice.Skip, bool applyToAll = false) =>
        _engine.Execute(job, request =>
        {
            Interlocked.Increment(ref _asked);
            request.Answer(new ConflictResolution(answer, applyToAll));
        }, _ => { });

    private static string[] PartFiles(string folder) => Directory.GetFiles(folder, "*" + TransferEngine.PartSuffix, SearchOption.AllDirectories);

    [Fact]
    public void Copies_a_folder_tree_and_leaves_no_partial_files()
    {
        _temp.File(@"src\Docs\a.txt", "alpha");
        _temp.File(@"src\Docs\sub\b.txt", "beta");
        _temp.Folder(@"src\Docs\empty");
        var dest = _temp.Folder("dest");

        var job = Job(TransferKind.Copy, dest, _temp.Combine(@"src\Docs"));
        Run(job);

        Assert.Equal("alpha", File.ReadAllText(Path.Combine(dest, @"Docs\a.txt")));
        Assert.Equal("beta", File.ReadAllText(Path.Combine(dest, @"Docs\sub\b.txt")));
        Assert.True(Directory.Exists(Path.Combine(dest, @"Docs\empty")));
        Assert.Empty(PartFiles(dest));
        Assert.Equal(2, job.FilesDone);
        Assert.Empty(job.Errors);
        Assert.True(File.Exists(_temp.Combine(@"src\Docs\a.txt")), "a copy keeps the original");
    }

    [Fact]
    public void Skip_keeps_the_existing_file_untouched()
    {
        var source = _temp.File(@"src\report.txt", "new");
        var existing = _temp.File(@"dest\report.txt", "old");

        var job = Job(TransferKind.Copy, _temp.Combine("dest"), source);
        Run(job, ConflictChoice.Skip);

        Assert.Equal("old", File.ReadAllText(existing));
        Assert.Equal(1, job.FilesSkipped);
        Assert.Empty(_bin.Recycled);
        Assert.Equal(1, _asked);
    }

    [Fact]
    public void Keep_both_gives_the_incoming_file_a_new_name()
    {
        var source = _temp.File(@"src\report.txt", "new");
        _temp.File(@"dest\report.txt", "old");

        Run(Job(TransferKind.Copy, _temp.Combine("dest"), source), ConflictChoice.KeepBoth);

        Assert.Equal("old", File.ReadAllText(_temp.Combine(@"dest\report.txt")));
        Assert.Equal("new", File.ReadAllText(_temp.Combine(@"dest\report (2).txt")));
    }

    [Fact]
    public void Replace_sends_the_existing_file_to_the_recycle_bin_after_the_copy()
    {
        var source = _temp.File(@"src\report.txt", "new");
        var existing = _temp.File(@"dest\report.txt", "old");

        var job = Job(TransferKind.Copy, _temp.Combine("dest"), source);
        Run(job, ConflictChoice.Replace);

        Assert.Equal("new", File.ReadAllText(existing));
        Assert.Equal([existing], _bin.Recycled);
        Assert.True(job.Results.Single().ReplacedInRecycleBin);
    }

    [Fact]
    public void Replace_keeps_the_existing_file_when_the_recycle_bin_refuses()
    {
        var source = _temp.File(@"src\report.txt", "new");
        var existing = _temp.File(@"dest\report.txt", "old");
        _bin.Refuse = true;

        var job = Job(TransferKind.Copy, _temp.Combine("dest"), source);
        Run(job, ConflictChoice.Replace);

        Assert.Equal("old", File.ReadAllText(existing));
        Assert.Single(job.Errors);
        Assert.Empty(PartFiles(_temp.Combine("dest")));
    }

    [Fact]
    public void Apply_to_all_asks_only_once()
    {
        for (var i = 0; i < 3; i++)
        {
            _temp.File($@"src\f{i}.txt", "new");
            _temp.File($@"dest\f{i}.txt", "old");
        }

        var job = Job(TransferKind.Copy, _temp.Combine("dest"), [.. Enumerable.Range(0, 3).Select(i => _temp.Combine($@"src\f{i}.txt"))]);
        Run(job, ConflictChoice.Skip, applyToAll: true);

        Assert.Equal(1, _asked);
        Assert.Equal(3, job.FilesSkipped);
    }

    [Fact]
    public void Folders_merge_and_only_files_are_asked_about()
    {
        _temp.File(@"src\Photos\new.jpg", "n");
        _temp.File(@"src\Photos\same.jpg", "incoming");
        _temp.File(@"dest\Photos\same.jpg", "existing");
        _temp.File(@"dest\Photos\keep.jpg", "k");

        Run(Job(TransferKind.Copy, _temp.Combine("dest"), _temp.Combine(@"src\Photos")), ConflictChoice.Skip);

        Assert.Equal(1, _asked);
        Assert.True(File.Exists(_temp.Combine(@"dest\Photos\new.jpg")));
        Assert.True(File.Exists(_temp.Combine(@"dest\Photos\keep.jpg")));
        Assert.Equal("existing", File.ReadAllText(_temp.Combine(@"dest\Photos\same.jpg")));
    }

    [Fact]
    public void A_file_cannot_replace_a_folder_of_the_same_name()
    {
        var source = _temp.File(@"src\thing", "file");
        _temp.File(@"dest\thing\inside.txt", "keep");
        TransferConflict? seen = null;

        _engine.Execute(Job(TransferKind.Copy, _temp.Combine("dest"), source), request =>
        {
            seen = request.Conflict;
            request.Answer(new ConflictResolution(ConflictChoice.Replace));
        }, _ => { });

        Assert.False(seen!.CanReplace);
        Assert.True(File.Exists(_temp.Combine(@"dest\thing\inside.txt")));
        Assert.Empty(_bin.Recycled);
    }

    [Fact]
    public void Move_on_the_same_drive_removes_the_originals_but_keeps_skipped_items()
    {
        _temp.File(@"src\Box\a.txt", "a");
        _temp.File(@"src\Box\b.txt", "b");
        _temp.File(@"dest\Box\b.txt", "existing");

        var job = Job(TransferKind.Move, _temp.Combine("dest"), _temp.Combine(@"src\Box"));
        Run(job, ConflictChoice.Skip);

        Assert.True(File.Exists(_temp.Combine(@"dest\Box\a.txt")));
        Assert.False(File.Exists(_temp.Combine(@"src\Box\a.txt")));
        Assert.True(File.Exists(_temp.Combine(@"src\Box\b.txt")), "a skipped item stays where it was");
        Assert.Equal("existing", File.ReadAllText(_temp.Combine(@"dest\Box\b.txt")));
    }

    [Fact]
    public void Moving_a_whole_folder_without_conflicts_is_one_rename()
    {
        _temp.File(@"src\Box\a.txt", "a");
        var job = Job(TransferKind.Move, _temp.Folder("dest"), _temp.Combine(@"src\Box"));
        Run(job);

        Assert.False(Directory.Exists(_temp.Combine(@"src\Box")));
        Assert.True(File.Exists(_temp.Combine(@"dest\Box\a.txt")));
        Assert.Equal(0, _copier.Calls);
    }

    [Fact]
    public void Copying_into_the_same_folder_makes_a_copy_name()
    {
        var source = _temp.File(@"src\report.txt", "r");
        Run(Job(TransferKind.Copy, _temp.Combine("src"), source));
        Run(Job(TransferKind.Copy, _temp.Combine("src"), source));

        Assert.True(File.Exists(_temp.Combine(@"src\report - Copy.txt")));
        Assert.True(File.Exists(_temp.Combine(@"src\report - Copy (2).txt")));
        Assert.Equal(0, _asked);
    }

    [Fact]
    public void A_folder_cannot_go_inside_itself()
    {
        _temp.File(@"src\Box\a.txt", "a");
        var job = Job(TransferKind.Copy, _temp.Combine(@"src\Box"), _temp.Combine(@"src\Box"));
        Run(job);

        Assert.Single(job.Errors);
        Assert.Contains("inside itself", job.Errors[0].Message);
    }

    [Fact]
    public void Access_denied_is_recorded_per_file_and_the_rest_continue()
    {
        var locked = _temp.File(@"src\locked.txt", "l");
        var fine = _temp.File(@"src\fine.txt", "f");
        _copier.FailWith = s => s == locked ? new TransferIOException(5, "Access is denied.") : null;

        var job = Job(TransferKind.Copy, _temp.Folder("dest"), locked, fine);
        Run(job);

        Assert.True(File.Exists(_temp.Combine(@"dest\fine.txt")));
        var error = Assert.Single(job.Errors);
        Assert.True(error.CanRetryWithWindows);
        Assert.Empty(PartFiles(_temp.Combine("dest")));
    }

    [Fact]
    public void A_full_disk_pauses_and_the_file_is_copied_again_on_resume()
    {
        var source = _temp.File(@"src\big.bin", "data");
        var full = true;
        _copier.FailWith = _ => full ? new TransferIOException(112, "There is not enough space on the disk.") : null;
        var job = Job(TransferKind.Copy, _temp.Folder("dest"), source);

        var worker = Task.Run(() => Run(job));
        Assert.True(SpinWait.SpinUntil(() => job.State == TransferState.Paused, TimeSpan.FromSeconds(10)));
        Assert.Contains("full", job.Message);

        full = false;
        job.RunGate.Set();
        Assert.True(worker.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal("data", File.ReadAllText(_temp.Combine(@"dest\big.bin")));
        Assert.Empty(job.Errors);
        Assert.Null(job.Message);
    }

    [Fact]
    public void A_missing_destination_drive_interrupts_the_transfer()
    {
        var letter = "ZYXWVUTSRQPONMLKJIHG".First(l => !Directory.Exists($"{l}:\\"));
        var source = _temp.File(@"src\a.txt", "a");

        Assert.Throws<TransferInterruptedException>(() => Run(Job(TransferKind.Copy, $@"{letter}:\Backup", source)));
    }

    [Fact]
    public void Cancelling_deletes_the_partial_file()
    {
        var source = _temp.File(@"src\a.txt", "a");
        _copier.Block = new ManualResetEventSlim();
        var job = Job(TransferKind.Copy, _temp.Folder("dest"), source);

        var worker = Task.Run(() => Run(job));
        Assert.True(_copier.Started.Wait(TimeSpan.FromSeconds(10)));
        job.Cancellation.Cancel();

        var error = Assert.ThrowsAny<AggregateException>(() => worker.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.Empty(Directory.GetFiles(_temp.Combine("dest")));
    }

    [Fact]
    public void Verification_failure_removes_the_copy_and_keeps_the_original()
    {
        var source = _temp.File(@"src\a.txt", "original");
        _copier.Corrupt = _ => true;
        var job = new TransferJob(1, TransferKind.Copy, [source], _temp.Folder("dest"), new TransferOptions(Verify: true), DateTimeOffset.Now);

        Run(job);

        Assert.Contains("Verification failed", Assert.Single(job.Errors).Message);
        Assert.Empty(Directory.GetFiles(_temp.Combine("dest")));
        Assert.Equal("original", File.ReadAllText(source));
    }

    [Fact]
    public void Verification_passes_for_a_good_copy()
    {
        var source = _temp.File(@"src\a.txt", "original");
        var job = new TransferJob(1, TransferKind.Copy, [source], _temp.Folder("dest"), new TransferOptions(Verify: true), DateTimeOffset.Now);

        Run(job);

        Assert.Empty(job.Errors);
        Assert.Equal("original", File.ReadAllText(_temp.Combine(@"dest\a.txt")));
    }

    [Fact]
    public void A_resumed_transfer_recognises_files_already_copied()
    {
        _temp.File(@"src\Box\a.txt", "a");
        _temp.File(@"src\Box\b.txt", "b");
        var dest = _temp.Folder("dest");
        Run(Job(TransferKind.Copy, dest, _temp.Combine(@"src\Box")));
        File.Delete(Path.Combine(dest, @"Box\b.txt")); // pretend the first run stopped before b
        var calls = _copier.Calls;

        var retry = Job(TransferKind.Copy, dest, _temp.Combine(@"src\Box"));
        retry.IsResume = true;
        Run(retry, ConflictChoice.Replace);

        Assert.Equal(0, _asked);
        Assert.Equal(calls + 1, _copier.Calls);
        Assert.Equal(2, retry.FilesDone);
        Assert.Empty(_bin.Recycled);
    }

    [Fact]
    public void Real_copy_engine_keeps_content_and_timestamp()
    {
        var source = _temp.File(@"src\a.txt", "hello", new DateTime(2020, 5, 1, 12, 0, 0));
        var engine = new TransferEngine(new Win32FileCopier(), _bin, _log);
        var job = Job(TransferKind.Copy, _temp.Folder("dest"), source);

        engine.Execute(job, r => r.Answer(new ConflictResolution(ConflictChoice.Skip)), _ => { });

        var copy = _temp.Combine(@"dest\a.txt");
        Assert.Equal("hello", File.ReadAllText(copy));
        Assert.Equal(File.GetLastWriteTimeUtc(source), File.GetLastWriteTimeUtc(copy));
        Assert.Equal(5, job.BytesDone);
    }
}
