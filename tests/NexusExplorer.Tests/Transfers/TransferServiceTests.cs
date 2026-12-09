namespace NexusExplorer.Tests.Transfers;

public sealed class TransferServiceTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly TestLogger _log = new();
    private readonly TestSettings _settings = new();
    private readonly NexusDatabase _database;

    public TransferServiceTests()
    {
        _database = new NexusDatabase(_temp.Combine("nexus.db"), _log);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private TransferService Service(IFileCopier? copier = null) =>
        new(new TransferEngine(copier ?? new TestCopier(), new TestRecycleBin(_temp.Combine("bin")), _log),
            new TransferStore(_database, _log), _settings, _log);

    [Fact]
    public async Task Queued_transfers_run_one_after_another_and_finish()
    {
        _temp.File(@"src\a.txt", "a");
        _temp.File(@"src\b.txt", "b");
        var dest = _temp.Folder("dest");
        using var service = Service();

        var first = service.Enqueue(TransferKind.Copy, [_temp.Combine(@"src\a.txt")], dest);
        var second = service.Enqueue(TransferKind.Copy, [_temp.Combine(@"src\b.txt")], dest);

        Assert.Equal(TransferState.Completed, await service.WhenStoppedAsync(first).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(TransferState.Completed, await service.WhenStoppedAsync(second).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(File.Exists(Path.Combine(dest, "b.txt")));
        Assert.True(first.Id > 0 && second.Id > first.Id);
        Assert.True(first.Finished <= second.Started || second.Started <= first.Finished, "both ran");
    }

    [Fact]
    public async Task Conflicts_are_raised_and_wait_for_an_answer()
    {
        _temp.File(@"src\a.txt", "new");
        _temp.File(@"dest\a.txt", "old");
        using var service = Service();
        service.ConflictRaised += (_, request) => Task.Run(async () =>
        {
            await Task.Delay(100);
            request.Answer(new ConflictResolution(ConflictChoice.KeepBoth));
        });

        var job = service.Enqueue(TransferKind.Copy, [_temp.Combine(@"src\a.txt")], _temp.Combine("dest"));

        Assert.Equal(TransferState.Completed, await service.WhenStoppedAsync(job).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("new", File.ReadAllText(_temp.Combine(@"dest\a (2).txt")));
        Assert.Equal("old", File.ReadAllText(_temp.Combine(@"dest\a.txt")));
    }

    [Fact]
    public async Task Cancel_while_waiting_for_an_answer_stops_the_transfer()
    {
        _temp.File(@"src\a.txt", "new");
        _temp.File(@"dest\a.txt", "old");
        using var service = Service();
        TransferJob? job = null;
        service.ConflictRaised += (_, request) => Task.Run(() => service.Cancel(request.Job));

        job = service.Enqueue(TransferKind.Copy, [_temp.Combine(@"src\a.txt")], _temp.Combine("dest"));

        Assert.Equal(TransferState.Cancelled, await service.WhenStoppedAsync(job).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("old", File.ReadAllText(_temp.Combine(@"dest\a.txt")));
    }

    [Fact]
    public async Task Partial_failures_finish_with_errors_and_can_be_retried()
    {
        var locked = _temp.File(@"src\locked.txt", "l");
        _temp.File(@"src\fine.txt", "f");
        var copier = new TestCopier { FailWith = s => s == locked ? new TransferIOException(32, "In use.") : null };
        using var service = Service(copier);

        var job = service.Enqueue(TransferKind.Copy, [locked, _temp.Combine(@"src\fine.txt")], _temp.Folder("dest"));
        Assert.Equal(TransferState.CompletedWithErrors, await service.WhenStoppedAsync(job).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("open in another program", Assert.Single(job.Errors).Message);

        copier.FailWith = null;
        Assert.True(service.Retry(job));
        Assert.Equal(TransferState.Completed, await service.WhenStoppedAsync(job).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(File.Exists(_temp.Combine(@"dest\locked.txt")));
    }

    [Fact]
    public async Task A_transfer_cut_off_by_closing_comes_back_interrupted_without_its_partial_file()
    {
        var store = new TransferStore(_database, _log);
        var job = new TransferJob(0, TransferKind.Copy, [_temp.Combine(@"src\big.bin")], _temp.Folder("dest"), new TransferOptions(), DateTimeOffset.Now)
        {
            State = TransferState.Running,
        };
        store.Add(job);
        var part = _temp.File(@"dest\big.bin" + TransferEngine.PartSuffix, "half");
        job.TempPath = part;
        store.Save(job);

        // Next start (same process here, so not "still running elsewhere").
        var recovered = await new TransferStore(_database, _log).RecoverAsync(50);

        var back = Assert.Single(recovered);
        Assert.Equal(TransferState.Interrupted, back.State);
        Assert.False(File.Exists(part));
        Assert.Equal(job.Sources, back.Sources);
    }

    [Fact]
    public async Task Clear_finished_keeps_interrupted_transfers()
    {
        _temp.File(@"src\a.txt", "a");
        using (var service = Service())
        {
            var done = service.Enqueue(TransferKind.Copy, [_temp.Combine(@"src\a.txt")], _temp.Folder("dest"));
            await service.WhenStoppedAsync(done).WaitAsync(TimeSpan.FromSeconds(10));
            var store = new TransferStore(_database, _log);
            var stuck = new TransferJob(0, TransferKind.Copy, [_temp.Combine(@"src\a.txt")], _temp.Combine("dest"), new TransferOptions(), DateTimeOffset.Now) { State = TransferState.Interrupted };
            store.Add(stuck);
            store.Save(stuck);
            service.ClearFinished();
        }

        var left = await new TransferStore(_database, _log).RecoverAsync(50);
        Assert.Equal(TransferState.Interrupted, Assert.Single(left).State);
    }
}
