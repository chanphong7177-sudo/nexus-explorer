namespace NexusExplorer.Services.Transfers;

public enum TransferKind
{
    Copy = 0,
    Move = 1,
}

public enum TransferState
{
    Queued = 0,
    /// <summary>Listing the items and adding up sizes.</summary>
    Scanning = 1,
    Running = 2,
    /// <summary>Paused by the user, or because the destination is full (see <see cref="TransferJob.Message"/>).</summary>
    Paused = 3,
    /// <summary>Waiting for the user to answer a conflict.</summary>
    WaitingForAnswer = 4,
    Completed = 5,
    /// <summary>Finished, but some items were skipped or failed (see <see cref="TransferJob.Errors"/>).</summary>
    CompletedWithErrors = 6,
    Failed = 7,
    Cancelled = 8,
    /// <summary>Stopped by something outside the app: the app closed, or a drive disappeared. Can be retried.</summary>
    Interrupted = 9,
}

public static class TransferStates
{
    public static bool IsFinished(this TransferState state) =>
        state is TransferState.Completed or TransferState.CompletedWithErrors or TransferState.Failed or TransferState.Cancelled;

    /// <summary>A worker owns the job right now.</summary>
    public static bool IsActive(this TransferState state) =>
        state is TransferState.Scanning or TransferState.Running or TransferState.Paused or TransferState.WaitingForAnswer;
}

public enum ConflictChoice
{
    /// <summary>The existing item goes to the Recycle Bin and the incoming one takes its name.</summary>
    Replace,
    Skip,
    /// <summary>The incoming item gets a free name such as "report (2).docx".</summary>
    KeepBoth,
    /// <summary>Stops the whole transfer.</summary>
    CancelTransfer,
}

/// <summary>An item that already exists at the destination.</summary>
/// <param name="CanReplace">False when one side is a folder and the other a file: replacing would delete a folder.</param>
public sealed record TransferConflict(
    string SourcePath,
    string DestinationPath,
    bool SourceIsFolder,
    bool DestinationIsFolder,
    long SourceSize,
    DateTime SourceModified,
    long DestinationSize,
    DateTime DestinationModified,
    bool CanReplace);

public sealed record ConflictResolution(ConflictChoice Choice, bool ApplyToAll = false);

/// <summary>A conflict the worker is waiting on. Answer it once with <see cref="Answer"/>.</summary>
public sealed class ConflictRequest(TransferJob job, TransferConflict conflict, int remaining)
{
    private readonly TaskCompletionSource<ConflictResolution> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TransferJob Job { get; } = job;
    public TransferConflict Conflict { get; } = conflict;

    /// <summary>Conflicts known so far in this transfer that are still unanswered, including this one.</summary>
    public int Remaining { get; } = remaining;

    public Task<ConflictResolution> Answered => _answer.Task;

    public bool IsAnswered => _answer.Task.IsCompleted;

    public void Answer(ConflictResolution resolution) => _answer.TrySetResult(resolution);
}

/// <summary>One item that was skipped or failed.</summary>
/// <param name="CanRetryWithWindows">Access was denied: the Windows copy engine can ask for administrator permission.</param>
public sealed record TransferError(string Path, string Message, bool CanRetryWithWindows = false);

/// <summary>What happened to one item (for the operation history and undo).</summary>
public enum TransferItemAction
{
    /// <summary>Created at <see cref="TransferItemResult.Destination"/> as a copy of the source.</summary>
    Copied,
    /// <summary>Moved from the source to the destination.</summary>
    Moved,
    /// <summary>A folder created at the destination.</summary>
    FolderCreated,
}

/// <param name="ReplacedInRecycleBin">The item that was at the destination before went to the Recycle Bin.</param>
public sealed record TransferItemResult(TransferItemAction Action, string Source, string Destination, bool ReplacedInRecycleBin = false);

public sealed record TransferOptions(bool Verify = false);

/// <summary>A copy or move failed because of the file system (error code from Windows).</summary>
public sealed class TransferIOException(int code, string message) : IOException(message)
{
    public int Code { get; } = code;
}
