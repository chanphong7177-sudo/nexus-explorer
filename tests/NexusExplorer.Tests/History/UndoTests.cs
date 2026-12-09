namespace NexusExplorer.Tests.History;

/// <summary>A Recycle Bin laid out like the real one ($I info + $R data), inside the test folder.</summary>
internal sealed class FakeRecycleBin(string folder) : IRecycleBin
{
    public string Folder { get; } = folder;

    public string? Recycle(string path)
    {
        Directory.CreateDirectory(Folder);
        var id = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant() + Path.GetExtension(path);
        var size = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (Directory.Exists(path))
        {
            Directory.Move(path, Path.Combine(Folder, "$R" + id));
        }
        else
        {
            File.Move(path, Path.Combine(Folder, "$R" + id));
        }

        RecycleBinRestorer.Write(Path.Combine(Folder, "$I" + id), path, size, DateTimeOffset.Now);
        return null;
    }
}

public sealed class UndoTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly TestLogger _log = new();
    private readonly NexusDatabase _database;
    private readonly OperationHistory _history;
    private readonly FakeRecycleBin _bin;
    private readonly RecycleBinRestorer _restorer;
    private readonly TransferService _transfers;
    private readonly UndoService _undo;

    public UndoTests()
    {
        _database = new NexusDatabase(_temp.Combine("nexus.db"), _log);
        _history = new OperationHistory(_database, _log);
        _bin = new FakeRecycleBin(_temp.Combine("$Recycle.Bin"));
        _restorer = new RecycleBinRestorer(_log, _ => _bin.Folder);
        _transfers = new TransferService(new TransferEngine(new Transfers.TestCopier(), _bin, _log), new TransferStore(_database, _log), new TestSettings(), _log);
        _undo = new UndoService(_history, _bin, _restorer, _transfers, _log);
    }

    public void Dispose()
    {
        _transfers.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private OperationRecord Record(OperationKind kind, params OperationItem[] items)
    {
        var record = new OperationRecord { Kind = kind, Title = kind.ToString(), Started = DateTimeOffset.Now.AddSeconds(-5), Created = DateTimeOffset.Now, Items = items };
        _history.Record(record);
        return record;
    }

    private static OperationItem Copied(string source, string destination)
    {
        var info = new FileInfo(destination);
        return new OperationItem(source, destination, false, info.Length, info.LastWriteTimeUtc);
    }

    [Fact]
    public async Task History_is_saved_and_permanent_deletes_are_marked_not_undoable()
    {
        Record(OperationKind.Rename, new OperationItem(@"C:\x\a.txt", @"C:\x\b.txt"));
        Record(OperationKind.DeletePermanently, new OperationItem(@"C:\x\c.txt", ""));

        var loaded = await new OperationHistory(_database, _log).GetRecentAsync(10);

        Assert.Equal(2, loaded.Count);
        Assert.Equal(OperationKind.DeletePermanently, loaded[0].Kind);
        Assert.False(loaded[0].CanUndo);
        Assert.True(loaded[1].CanUndo);
        Assert.Equal(@"C:\x\b.txt", loaded[1].Items[0].Destination);
    }

    [Fact]
    public async Task Undo_copy_recycles_unchanged_copies_and_keeps_changed_ones()
    {
        var a = _temp.File(@"dest\Box\a.txt", "a");
        var b = _temp.File(@"dest\Box\b.txt", "b");
        var record = Record(OperationKind.Copy,
            new OperationItem(_temp.Combine(@"src\Box"), _temp.Combine(@"dest\Box"), IsFolder: true),
            Copied(_temp.Combine(@"src\Box\a.txt"), a),
            Copied(_temp.Combine(@"src\Box\b.txt"), b));
        File.AppendAllText(b, " edited");

        var result = await _undo.UndoAsync(record);

        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.True(Directory.Exists(_temp.Combine(@"dest\Box")), "a folder that still holds a kept file stays");
        Assert.Equal(OperationState.PartlyUndone, result.State);
        Assert.Contains("changed", result.Message);
    }

    [Fact]
    public async Task Undo_copy_removes_the_created_folder_when_empty()
    {
        var a = _temp.File(@"dest\Box\a.txt", "a");
        var record = Record(OperationKind.Copy,
            new OperationItem(_temp.Combine(@"src\Box"), _temp.Combine(@"dest\Box"), IsFolder: true),
            Copied(_temp.Combine(@"src\Box\a.txt"), a));

        var result = await _undo.UndoAsync(record);

        Assert.Equal(OperationState.Undone, result.State);
        Assert.False(Directory.Exists(_temp.Combine(@"dest\Box")));
        Assert.False(record.CanUndo);
        Assert.Equal(OperationState.Undone, (await _history.GetRecentAsync(1))[0].State);
    }

    [Fact]
    public async Task Undo_of_a_replacing_copy_brings_the_replaced_file_back()
    {
        var target = _temp.File(@"dest\report.txt", "old");
        var started = DateTimeOffset.Now.AddSeconds(-1);
        _bin.Recycle(target); // what Replace did
        _temp.File(@"dest\report.txt", "new");
        var record = new OperationRecord
        {
            Kind = OperationKind.Copy, Title = "Copy", Started = started, Created = DateTimeOffset.Now,
            Items = [Copied(_temp.Combine(@"src\report.txt"), target) with { ReplacedInRecycleBin = true }],
        };
        _history.Record(record);

        var result = await _undo.UndoAsync(record);

        Assert.Equal(OperationState.Undone, result.State);
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public async Task Undo_move_puts_items_back_and_recreates_their_folder()
    {
        var moved = _temp.File(@"dest\a.txt", "a");
        var original = _temp.Combine(@"src\gone\a.txt");
        var record = Record(OperationKind.Move, new OperationItem(original, moved));

        var result = await _undo.UndoAsync(record);

        Assert.Equal(OperationState.Undone, result.State);
        Assert.Equal("a", File.ReadAllText(original));
        Assert.False(File.Exists(moved));
    }

    [Fact]
    public async Task Undo_move_never_overwrites_a_new_item_in_the_old_place()
    {
        var moved = _temp.File(@"dest\a.txt", "moved");
        var original = _temp.File(@"src\a.txt", "someone else");
        var record = Record(OperationKind.Move, new OperationItem(original, moved));

        var result = await _undo.UndoAsync(record);

        Assert.Equal(OperationState.Done, result.State);
        Assert.Equal("someone else", File.ReadAllText(original));
        Assert.Equal("moved", File.ReadAllText(moved));
        Assert.True(record.CanUndo);
    }

    [Fact]
    public async Task Undo_rename_and_batch_rename_swap()
    {
        var renamed = _temp.File(@"r\new.txt", "x");
        var record = Record(OperationKind.Rename, new OperationItem(_temp.Combine(@"r\old.txt"), renamed));
        Assert.Equal(OperationState.Undone, (await _undo.UndoAsync(record)).State);
        Assert.True(File.Exists(_temp.Combine(@"r\old.txt")));

        // a.txt and b.txt were swapped by a batch rename.
        _temp.File(@"s\a.txt", "was b");
        _temp.File(@"s\b.txt", "was a");
        var batch = Record(OperationKind.BatchRename,
            new OperationItem(_temp.Combine(@"s\a.txt"), _temp.Combine(@"s\b.txt")),
            new OperationItem(_temp.Combine(@"s\b.txt"), _temp.Combine(@"s\a.txt")));

        Assert.Equal(OperationState.Undone, (await _undo.UndoAsync(batch)).State);
        Assert.Equal("was a", File.ReadAllText(_temp.Combine(@"s\a.txt")));
        Assert.Equal("was b", File.ReadAllText(_temp.Combine(@"s\b.txt")));
    }

    [Fact]
    public async Task Undo_recycle_restores_from_the_recycle_bin_unless_the_name_is_taken()
    {
        var a = _temp.File(@"d\a.txt", "a");
        var b = _temp.File(@"d\b.txt", "b");
        var started = DateTimeOffset.Now.AddSeconds(-1);
        _bin.Recycle(a);
        _bin.Recycle(b);
        _temp.File(@"d\b.txt", "new b");
        var record = new OperationRecord
        {
            Kind = OperationKind.Recycle, Title = "Delete", Started = started, Created = DateTimeOffset.Now,
            Items = [new OperationItem(a, ""), new OperationItem(b, "")],
        };
        _history.Record(record);

        var result = await _undo.UndoAsync(record);

        Assert.Equal(OperationState.PartlyUndone, result.State);
        Assert.Equal("a", File.ReadAllText(a));
        Assert.Equal("new b", File.ReadAllText(b));
        Assert.Single(Directory.GetFiles(_bin.Folder, "$I*")); // b's old copy is still in the bin
    }

    [Fact]
    public void Restorer_ignores_items_deleted_before_the_operation()
    {
        var a = _temp.File(@"d\a.txt", "a");
        _bin.Recycle(a);

        Assert.NotNull(_restorer.Restore(a, DateTimeOffset.Now.AddMinutes(5)));
        Assert.False(File.Exists(a));
        Assert.Null(_restorer.Restore(a, DateTimeOffset.Now.AddMinutes(-5)));
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task Undo_new_folder_only_when_still_empty()
    {
        var empty = _temp.Folder("New folder");
        var used = _temp.Folder("New folder (2)");
        _temp.File(@"New folder (2)\note.txt", "n");

        var r1 = Record(OperationKind.NewFolder, new OperationItem("", empty, IsFolder: true));
        var r2 = Record(OperationKind.NewFolder, new OperationItem("", used, IsFolder: true));

        Assert.Equal(OperationState.Undone, (await _undo.UndoAsync(r1)).State);
        Assert.Equal(OperationState.Done, (await _undo.UndoAsync(r2)).State);
        Assert.False(Directory.Exists(empty));
        Assert.True(Directory.Exists(used));
    }

    [Fact]
    public async Task A_finished_transfer_becomes_an_undoable_record()
    {
        _temp.File(@"src\Box\a.txt", "a");
        var dest = _temp.Folder("dest");
        var job = _transfers.Enqueue(TransferKind.Copy, [_temp.Combine(@"src\Box")], dest);
        await _transfers.WhenStoppedAsync(job).WaitAsync(TimeSpan.FromSeconds(10));

        var record = TransferHistory.From(job)!;
        _history.Record(record);
        Assert.Equal(OperationKind.Copy, record.Kind);
        Assert.Equal(2, record.Items.Count); // the folder and the file

        Assert.Equal(OperationState.Undone, (await _undo.UndoAsync(record)).State);
        Assert.False(Directory.Exists(Path.Combine(dest, "Box")));
        Assert.True(File.Exists(_temp.Combine(@"src\Box\a.txt")));
    }
}
