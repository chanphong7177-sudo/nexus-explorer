namespace NexusExplorer.Services.Transfers;

/// <summary>
/// One copy or move in the Transfer Center. The worker updates it; the UI reads it (all members are
/// safe to read from any thread).
/// </summary>
public sealed class TransferJob
{
    private readonly object _gate = new();
    private readonly List<TransferError> _errors = [];
    private readonly List<TransferItemResult> _results = [];
    private readonly ManualResetEventSlim _running = new(initialState: true);
    private long _bytesTotal;
    private long _bytesDone;
    private int _filesTotal;
    private int _filesDone;
    private int _filesSkipped;
    private TransferState _state;
    private string? _message;
    private string? _currentItem;
    private ConflictRequest? _pendingConflict;
    private double _bytesPerSecond;

    public TransferJob(long id, TransferKind kind, IReadOnlyList<string> sources, string destination, TransferOptions options, DateTimeOffset created)
    {
        Id = id;
        Kind = kind;
        Sources = sources;
        Destination = destination;
        Options = options;
        Created = created;
    }

    public long Id { get; internal set; }
    public TransferKind Kind { get; }
    public IReadOnlyList<string> Sources { get; }
    public string Destination { get; }
    public TransferOptions Options { get; }
    public DateTimeOffset Created { get; }
    public DateTimeOffset? Started { get; internal set; }
    public DateTimeOffset? Finished { get; internal set; }

    /// <summary>Set by the user to run before other queued transfers.</summary>
    public int Priority { get; internal set; }

    public TransferState State
    {
        get { lock (_gate) { return _state; } }
        internal set { lock (_gate) { _state = value; } Changed?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Why the job is paused or stopped, in words for the user.</summary>
    public string? Message
    {
        get { lock (_gate) { return _message; } }
        internal set { lock (_gate) { _message = value; } }
    }

    public string? CurrentItem
    {
        get { lock (_gate) { return _currentItem; } }
        internal set { lock (_gate) { _currentItem = value; } }
    }

    public ConflictRequest? PendingConflict
    {
        get { lock (_gate) { return _pendingConflict; } }
        internal set { lock (_gate) { _pendingConflict = value; } }
    }

    public long BytesTotal { get => Interlocked.Read(ref _bytesTotal); internal set => Interlocked.Exchange(ref _bytesTotal, value); }
    public long BytesDone { get => Interlocked.Read(ref _bytesDone); internal set => Interlocked.Exchange(ref _bytesDone, value); }
    public int FilesTotal { get => Volatile.Read(ref _filesTotal); internal set => Volatile.Write(ref _filesTotal, value); }
    public int FilesDone { get => Volatile.Read(ref _filesDone); internal set => Volatile.Write(ref _filesDone, value); }
    public int FilesSkipped { get => Volatile.Read(ref _filesSkipped); internal set => Volatile.Write(ref _filesSkipped, value); }

    public double BytesPerSecond
    {
        get { lock (_gate) { return _bytesPerSecond; } }
        internal set { lock (_gate) { _bytesPerSecond = value; } }
    }

    /// <summary>Runs again after an interruption: files the earlier run finished are recognised, not asked about.</summary>
    internal bool IsResume { get; set; }

    /// <summary>Partial file being written right now (deleted if the job stops).</summary>
    internal string? TempPath { get; set; }

    internal CancellationTokenSource Cancellation { get; set; } = new();

    /// <summary>Set while the job may run; reset while paused.</summary>
    internal ManualResetEventSlim RunGate => _running;

    public bool IsPauseRequested => !_running.IsSet;

    public IReadOnlyList<TransferError> Errors
    {
        get { lock (_gate) { return [.. _errors]; } }
    }

    /// <summary>Every item created or moved, in order (for the history and undo).</summary>
    public IReadOnlyList<TransferItemResult> Results
    {
        get { lock (_gate) { return [.. _results]; } }
    }

    public double Fraction => BytesTotal > 0
        ? Math.Clamp((double)BytesDone / BytesTotal, 0, 1)
        : FilesTotal > 0 ? Math.Clamp((double)(FilesDone + FilesSkipped) / FilesTotal, 0, 1) : 0;

    public TimeSpan? Remaining
    {
        get
        {
            var speed = BytesPerSecond;
            var left = BytesTotal - BytesDone;
            return speed > 1 && left > 0 && State == TransferState.Running ? TimeSpan.FromSeconds(left / speed) : null;
        }
    }

    /// <summary>"Copy 3 items to Backup", "Move report.docx to D:\".</summary>
    public string Title
    {
        get
        {
            var verb = Kind == TransferKind.Copy ? "Copy" : "Move";
            var what = Sources.Count == 1
                ? $"“{Path.GetFileName(Path.TrimEndingDirectorySeparator(Sources[0]))}”"
                : $"{Sources.Count} items";
            var where = Path.GetFileName(Path.TrimEndingDirectorySeparator(Destination));
            return $"{verb} {what} to {(string.IsNullOrEmpty(where) ? Destination : where)}";
        }
    }

    /// <summary>Raised (on the worker thread) when <see cref="State"/> changes.</summary>
    public event EventHandler? Changed;

    internal void AddError(TransferError error)
    {
        lock (_gate)
        {
            _errors.Add(error);
        }
    }

    internal void ClearErrors()
    {
        lock (_gate)
        {
            _errors.Clear();
        }
    }

    internal void AddResult(TransferItemResult result)
    {
        lock (_gate)
        {
            _results.Add(result);
        }
    }

    internal void ClearResults()
    {
        lock (_gate)
        {
            _results.Clear();
        }
    }

    internal void AddBytes(long bytes) => Interlocked.Add(ref _bytesDone, bytes);

    internal void ResetProgress()
    {
        BytesDone = 0;
        BytesTotal = 0;
        FilesDone = 0;
        FilesTotal = 0;
        FilesSkipped = 0;
        BytesPerSecond = 0;
        CurrentItem = null;
        Message = null;
    }
}
