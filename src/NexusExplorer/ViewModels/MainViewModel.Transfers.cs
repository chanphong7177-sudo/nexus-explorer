namespace NexusExplorer.ViewModels;

/// <summary>Transfer Center commands (Command Center and Ctrl+Shift+J).</summary>
public sealed partial class MainViewModel
{
    private readonly ITransferService _transfers;

    /// <summary>Raised when the Transfer Center panel should open.</summary>
    public event EventHandler? TransferCenterRequested;

    /// <summary>Raised when the history panel should open.</summary>
    public event EventHandler? HistoryRequested;

    /// <summary>Raised for Ctrl+Z: undo the latest file operation.</summary>
    public event EventHandler? UndoRequested;

    private void RegisterTransferCommands(ICommandRegistry c)
    {
        const string history = CommandCategories.History;
        c.Register(Cmd("history.undo", "Undo the last file operation", history, "",
            Sync(() => UndoRequested?.Invoke(this, EventArgs.Empty)),
            "Copies go to the Recycle Bin, moves and renames go back, deleted items come back from the Recycle Bin. Nothing is overwritten.",
            keywords: ["undo", "revert", "restore", "go back"]));
        c.Register(Cmd("history.open", "History", history, "",
            Sync(() => HistoryRequested?.Invoke(this, EventArgs.Empty)),
            "Every copy, move, rename, delete and new item, with undo.",
            keywords: ["undo", "log", "recent operations", "activity"]));

        const string transfers = CommandCategories.Transfers;
        c.Register(Cmd("transfers.open", "Transfer Center", transfers, "",
            Sync(() => TransferCenterRequested?.Invoke(this, EventArgs.Empty)),
            "Copies and moves in progress, waiting or finished: pause, cancel, retry.",
            keywords: ["copy", "move", "progress", "queue", "downloads", "jobs"]));
        c.Register(Cmd("transfers.pauseall", "Pause all transfers", transfers, "",
            Sync(() =>
            {
                foreach (var job in _transfers.Jobs.Where(j => j.State is TransferState.Running or TransferState.Scanning))
                {
                    _transfers.Pause(job);
                }
            }),
            "Running copies and moves stop where they are until resumed.",
            () => _transfers.Jobs.Any(j => j.State is TransferState.Running or TransferState.Scanning) ? null : "No transfer is running.",
            keywords: ["stop", "hold"]));
        c.Register(Cmd("transfers.resumeall", "Resume all transfers", transfers, "",
            Sync(() =>
            {
                foreach (var job in _transfers.Jobs.Where(j => j.IsPauseRequested && j.State.IsActive()))
                {
                    _transfers.Resume(job);
                }
            }),
            "Paused copies and moves continue.",
            () => _transfers.Jobs.Any(j => j.IsPauseRequested && j.State.IsActive()) ? null : "No transfer is paused.",
            keywords: ["continue", "unpause"]));
        c.Register(Cmd("transfers.clearfinished", "Clear finished transfers", transfers, "",
            Sync(_transfers.ClearFinished),
            "Removes finished transfers from the list. Files are not touched.",
            () => _transfers.Jobs.Any(j => j.State.IsFinished()) ? null : "No finished transfers in the list.",
            keywords: ["clean", "history"]));
    }
}
