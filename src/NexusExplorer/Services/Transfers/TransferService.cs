namespace NexusExplorer.Services.Transfers;

/// <summary>
/// The Transfer Center: a queue of copies and moves that run in the background. Transfers run one at a
/// time by default (one disk working on one job is faster than two fighting); "Start now" runs one
/// beside the others. Jobs are saved, so an interrupted transfer can be retried after a restart.
/// </summary>
public interface ITransferService : IDisposable
{
    /// <summary>All jobs in this window, newest first.</summary>
    IReadOnlyList<TransferJob> Jobs { get; }

    /// <summary>Jobs queued, running, paused or waiting for an answer.</summary>
    int ActiveCount { get; }

    /// <summary>Raised (on any thread) when a job is added, removed or changes state.</summary>
    event EventHandler? JobsChanged;

    /// <summary>Raised (on a worker thread) when a job needs the user to choose. Answer the request once.</summary>
    event EventHandler<ConflictRequest>? ConflictRaised;

    /// <summary>Raised (on a worker thread) when a job stops: finished, cancelled, failed or interrupted.</summary>
    event EventHandler<TransferJob>? JobStopped;

    /// <summary>Loads recent and interrupted transfers from earlier sessions.</summary>
    Task InitializeAsync();

    TransferJob Enqueue(TransferKind kind, IReadOnlyList<string> sources, string destination, TransferOptions? options = null);

    /// <summary>Completes when the job next stops, with the state it stopped in.</summary>
    Task<TransferState> WhenStoppedAsync(TransferJob job);

    void Pause(TransferJob job);
    void Resume(TransferJob job);
    void Cancel(TransferJob job);

    /// <summary>Runs an interrupted, failed or partly failed job again. Finished files are recognised.</summary>
    bool Retry(TransferJob job);

    /// <summary>Starts a queued job now, beside the ones already running.</summary>
    void StartNow(TransferJob job);

    /// <summary>Puts a queued job first in line.</summary>
    void MoveToFront(TransferJob job);

    /// <summary>Removes a stopped job from the list (nothing on disk changes).</summary>
    void Remove(TransferJob job);

    void ClearFinished();
}

public sealed class TransferService : ITransferService
{
    private readonly TransferEngine _engine;
    private readonly ITransferStore _store;
    private readonly ISettingsService _settings;
    private readonly IAppLogger _log;
    private readonly object _gate = new();
    private readonly List<TransferJob> _jobs = [];
    private readonly Dictionary<TransferJob, TaskCompletionSource<TransferState>> _waiters = [];
    private readonly HashSet<TransferJob> _running = [];
    private int _nextPriority;
    private bool _disposed;

    public TransferService(TransferEngine engine, ITransferStore store, ISettingsService settings, IAppLogger log)
    {
        _engine = engine;
        _store = store;
        _settings = settings;
        _log = log;
    }

    public event EventHandler? JobsChanged;
    public event EventHandler<ConflictRequest>? ConflictRaised;
    public event EventHandler<TransferJob>? JobStopped;

    public IReadOnlyList<TransferJob> Jobs
    {
        get { lock (_gate) { return [.. _jobs]; } }
    }

    public int ActiveCount
    {
        get { lock (_gate) { return _jobs.Count(j => j.State == TransferState.Queued || j.State.IsActive()); } }
    }

    private int Parallel => Math.Clamp(_settings.Current.ParallelTransfers, 1, 4);

    public async Task InitializeAsync()
    {
        IReadOnlyList<TransferJob> recovered;
        try
        {
            recovered = await _store.RecoverAsync(TransferStore.MaxKept).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error("Transfers from the last session could not be loaded.", ex);
            return;
        }

        lock (_gate)
        {
            foreach (var job in recovered)
            {
                if (!_jobs.Any(j => j.Id == job.Id))
                {
                    _jobs.Add(job);
                }
            }

            _jobs.Sort((a, b) => b.Created.CompareTo(a.Created));
        }

        RaiseChanged();
    }

    public TransferJob Enqueue(TransferKind kind, IReadOnlyList<string> sources, string destination, TransferOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var job = new TransferJob(0, kind, [.. sources], destination, options ?? new TransferOptions(_settings.Current.VerifyTransfers), DateTimeOffset.Now)
        {
            State = TransferState.Queued,
        };
        _store.Add(job);
        lock (_gate)
        {
            _jobs.Insert(0, job);
        }

        _log.Info($"Transfer {job.Id} queued: {kind} {sources.Count} item(s) to {destination}.");
        RaiseChanged();
        Pump();
        return job;
    }

    public Task<TransferState> WhenStoppedAsync(TransferJob job)
    {
        lock (_gate)
        {
            if (!_waiters.TryGetValue(job, out var waiter))
            {
                if (job.State.IsFinished() || job.State == TransferState.Interrupted)
                {
                    return Task.FromResult(job.State);
                }

                waiter = new TaskCompletionSource<TransferState>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters[job] = waiter;
            }

            return waiter.Task;
        }
    }

    public void Pause(TransferJob job)
    {
        if (!job.State.IsActive())
        {
            return;
        }

        job.RunGate.Reset();
        job.Message = null;
        _log.Info($"Transfer {job.Id} paused.");
        RaiseChanged();
    }

    public void Resume(TransferJob job)
    {
        if (job.RunGate.IsSet)
        {
            return;
        }

        job.Message = null;
        job.RunGate.Set();
        _log.Info($"Transfer {job.Id} resumed.");
        RaiseChanged();
    }

    public void Cancel(TransferJob job)
    {
        bool wasQueued;
        lock (_gate)
        {
            wasQueued = job.State == TransferState.Queued && !_running.Contains(job);
            if (wasQueued)
            {
                job.State = TransferState.Cancelled;
                job.Finished = DateTimeOffset.Now;
            }
        }

        if (wasQueued)
        {
            _store.Save(job);
            Complete(job);
            RaiseChanged();
            return;
        }

        if (job.State.IsActive())
        {
            job.Cancellation.Cancel();
            job.RunGate.Set(); // a paused job wakes up to notice
        }
    }

    public bool Retry(TransferJob job)
    {
        lock (_gate)
        {
            if (_running.Contains(job) || job.State is TransferState.Queued || job.State.IsActive() || job.State == TransferState.Completed)
            {
                return false;
            }
        }

        if (!_store.TryClaim(job))
        {
            return false;
        }

        job.IsResume = true;
        job.ClearErrors();
        job.ClearResults(); // the earlier run's items are already in the history
        job.ResetProgress();
        job.Finished = null;
        job.Cancellation = new CancellationTokenSource();
        job.RunGate.Set();
        job.State = TransferState.Queued;
        _log.Info($"Transfer {job.Id} queued again.");
        RaiseChanged();
        Pump();
        return true;
    }

    public void StartNow(TransferJob job)
    {
        lock (_gate)
        {
            if (job.State != TransferState.Queued || _running.Contains(job))
            {
                return;
            }

            StartLocked(job);
        }

        RaiseChanged();
    }

    public void MoveToFront(TransferJob job)
    {
        lock (_gate)
        {
            job.Priority = ++_nextPriority;
        }

        RaiseChanged();
    }

    public void Remove(TransferJob job)
    {
        lock (_gate)
        {
            if (_running.Contains(job) || job.State == TransferState.Queued || job.State.IsActive())
            {
                return;
            }

            _jobs.Remove(job);
        }

        _store.Remove(job.Id);
        RaiseChanged();
    }

    public void ClearFinished()
    {
        lock (_gate)
        {
            _jobs.RemoveAll(j => j.State.IsFinished() && !_running.Contains(j));
        }

        _store.RemoveFinished();
        RaiseChanged();
    }

    /// <summary>
    /// The window is closing: running transfers stop now. Their partial files are deleted, and they are
    /// saved as Interrupted so the next start can offer to finish them.
    /// </summary>
    public void Dispose()
    {
        List<TransferJob> running;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            running = [.. _running];
            foreach (var job in _jobs.Where(j => j.State == TransferState.Queued && !_running.Contains(j)))
            {
                job.State = TransferState.Interrupted;
                job.Message = "NEXUS Explorer closed before this transfer started.";
                _store.Save(job);
            }
        }

        foreach (var job in running)
        {
            job.Cancellation.Cancel();
            job.RunGate.Set();
            job.PendingConflict?.Answer(new ConflictResolution(ConflictChoice.CancelTransfer));
        }

        // Give the workers a moment to delete their partial files and save their state.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            lock (_gate)
            {
                if (_running.Count == 0)
                {
                    return;
                }
            }

            Thread.Sleep(50);
        }

        _log.Warn("Some transfers did not stop within 3 seconds of closing.");
    }

    // ----- Scheduling ----------------------------------------------------------------------------

    private void Pump()
    {
        var started = false;
        lock (_gate)
        {
            while (!_disposed && _running.Count < Parallel)
            {
                var next = _jobs
                    .Where(j => j.State == TransferState.Queued && !_running.Contains(j))
                    .OrderByDescending(j => j.Priority)
                    .ThenBy(j => j.Created)
                    .ThenBy(j => j.Id)
                    .FirstOrDefault();
                if (next is null)
                {
                    break;
                }

                StartLocked(next);
                started = true;
            }
        }

        if (started)
        {
            RaiseChanged();
        }
    }

    private void StartLocked(TransferJob job)
    {
        _running.Add(job);
        job.Started ??= DateTimeOffset.Now;
        var worker = new Thread(() => Run(job))
        {
            IsBackground = true,
            Name = $"NEXUS transfer {job.Id}",
            Priority = ThreadPriority.BelowNormal,
        };
        worker.Start();
    }

    private void Run(TransferJob job)
    {
        job.Changed += OnJobChanged;
        try
        {
            _engine.Execute(job, request => ConflictRaised?.Invoke(this, request), _store.Save);
            job.State = job.Errors.Count > 0 ? TransferState.CompletedWithErrors : TransferState.Completed;
            job.Message = null;
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            if (_disposed)
            {
                job.State = TransferState.Interrupted;
                job.Message = "NEXUS Explorer closed before this transfer finished. Retry to finish it; files already done are recognised.";
            }
            else
            {
                job.State = TransferState.Cancelled;
                job.Message = job.Kind == TransferKind.Move
                    ? "Cancelled. Items already moved stay at the destination."
                    : "Cancelled. Files already copied stay at the destination.";
            }
        }
        catch (TransferInterruptedException ex)
        {
            job.State = TransferState.Interrupted;
            job.Message = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            job.State = TransferState.Failed;
            job.Message = ex.Message;
            _log.Warn($"Transfer {job.Id} failed.", ex);
        }
        catch (Exception ex)
        {
            job.State = TransferState.Failed;
            job.Message = $"Something went wrong: {ex.Message}";
            _log.Error($"Transfer {job.Id} failed unexpectedly.", ex);
        }
        finally
        {
            job.Changed -= OnJobChanged;
            if (job.TempPath is { } temp)
            {
                TransferEngine.TryDelete(temp);
                job.TempPath = null;
            }

            job.CurrentItem = null;
            job.BytesPerSecond = 0;
            job.PendingConflict = null;
            if (job.State.IsFinished())
            {
                job.Finished = DateTimeOffset.Now;
            }

            _store.Save(job);
            lock (_gate)
            {
                _running.Remove(job);
            }

            _log.Info($"Transfer {job.Id} stopped: {job.State}, {job.FilesDone} done, {job.FilesSkipped} skipped, {job.Errors.Count} problem(s).");
            Complete(job);
            JobStopped?.Invoke(this, job);
            RaiseChanged();
            Pump();
        }
    }

    private void Complete(TransferJob job)
    {
        TaskCompletionSource<TransferState>? waiter;
        lock (_gate)
        {
            _waiters.Remove(job, out waiter);
        }

        waiter?.TrySetResult(job.State);
    }

    private void OnJobChanged(object? sender, EventArgs e) => RaiseChanged();

    private void RaiseChanged()
    {
        try
        {
            JobsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _log.Warn("A transfer list listener failed.", ex);
        }
    }
}
