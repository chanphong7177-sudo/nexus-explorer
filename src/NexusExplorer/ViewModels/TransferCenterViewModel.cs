using Microsoft.UI.Dispatching;

namespace NexusExplorer.ViewModels;

/// <summary>One transfer in the Transfer Center list. <see cref="Refresh"/> copies the job's live state.</summary>
public sealed partial class TransferItemViewModel : ObservableObject
{
    public TransferItemViewModel(TransferJob job)
    {
        Job = job;
        Title = job.Title;
        StatusText = string.Empty;
        DetailText = string.Empty;
        Glyph = string.Empty;
        ErrorText = string.Empty;
        Refresh();
    }

    public TransferJob Job { get; }

    public string DestinationText => $"To {Job.Destination}";

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    /// <summary>The file being copied right now.</summary>
    [ObservableProperty]
    public partial string DetailText { get; set; }

    [ObservableProperty]
    public partial string Glyph { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    public partial bool ShowProgress { get; set; }

    [ObservableProperty]
    public partial bool IsPausedOrWaiting { get; set; }

    [ObservableProperty]
    public partial bool HasProblem { get; set; }

    [ObservableProperty]
    public partial bool CanPause { get; set; }

    [ObservableProperty]
    public partial bool CanResume { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    public partial bool CanRetry { get; set; }

    [ObservableProperty]
    public partial bool CanRemove { get; set; }

    [ObservableProperty]
    public partial bool CanStartNow { get; set; }

    [ObservableProperty]
    public partial bool CanRetryWithWindows { get; set; }

    [ObservableProperty]
    public partial bool HasErrors { get; set; }

    /// <summary>"3 problems" with the first few listed.</summary>
    [ObservableProperty]
    public partial string ErrorText { get; set; }

    public bool IsActive => Job.State == TransferState.Queued || Job.State.IsActive();

    public void Refresh()
    {
        var job = Job;
        var state = job.State;
        var verb = job.Kind == TransferKind.Copy ? "Copying" : "Moving";
        var done = job.BytesDone;
        var total = job.BytesTotal;
        var files = $"{job.FilesDone + job.FilesSkipped:N0} of {job.FilesTotal:N0} files";

        StatusText = state switch
        {
            TransferState.Queued => job.Priority > 0 ? "Waiting · next in line" : "Waiting for other transfers",
            TransferState.Scanning => "Counting items…",
            TransferState.Running => RunningText(job, verb, files),
            TransferState.Paused => job.Message ?? $"Paused · {Format.Bytes(done)} of {Format.Bytes(total)}",
            TransferState.WaitingForAnswer => "Waiting for your answer",
            TransferState.Completed => $"Done · {Format.Count(job.FilesDone, "item")}{(job.FilesSkipped > 0 ? $", {job.FilesSkipped:N0} skipped" : string.Empty)} · {Format.Bytes(total)}",
            TransferState.CompletedWithErrors => $"Done with problems · {Format.Count(job.FilesDone, "item")} done, {Format.Count(job.Errors.Count, "problem")}",
            TransferState.Failed => job.Message ?? "Failed.",
            TransferState.Cancelled => job.Message ?? "Cancelled.",
            TransferState.Interrupted => job.Message ?? "Interrupted. Retry to finish it.",
            _ => string.Empty,
        };

        DetailText = state is TransferState.Running or TransferState.Paused && job.CurrentItem is { } current
            ? Path.GetFileName(current)
            : string.Empty;

        Glyph = state switch
        {
            TransferState.Completed => "",
            TransferState.CompletedWithErrors => "",
            TransferState.Failed => "",
            TransferState.Cancelled => "",
            TransferState.Interrupted => "",
            TransferState.Paused => "",
            TransferState.WaitingForAnswer => "",
            _ => job.Kind == TransferKind.Copy ? "" : "",
        };

        var running = state is TransferState.Running or TransferState.Paused or TransferState.WaitingForAnswer or TransferState.Scanning;
        ShowProgress = running || state == TransferState.Queued;
        IsIndeterminate = state is TransferState.Scanning || (state == TransferState.Running && total == 0 && job.FilesTotal == 0);
        Progress = job.Fraction * 100;
        IsPausedOrWaiting = state is TransferState.Paused or TransferState.WaitingForAnswer;
        HasProblem = state is TransferState.Failed or TransferState.Interrupted or TransferState.CompletedWithErrors;

        CanPause = state is TransferState.Running or TransferState.Scanning && !job.IsPauseRequested;
        CanResume = job.IsPauseRequested && running;
        CanCancel = running || state == TransferState.Queued;
        CanStartNow = state == TransferState.Queued;
        CanRetry = state is TransferState.Interrupted or TransferState.Failed or TransferState.CompletedWithErrors or TransferState.Cancelled;
        CanRemove = !running && state != TransferState.Queued;

        var errors = job.Errors;
        HasErrors = errors.Count > 0 && !running;
        CanRetryWithWindows = HasErrors && errors.Any(e => e.CanRetryWithWindows);
        if (HasErrors)
        {
            var lines = errors.Take(4).Select(e => $"• {Path.GetFileName(e.Path)}: {e.Message}");
            var more = errors.Count > 4 ? $"\n…and {errors.Count - 4:N0} more (see the log for the full list)." : string.Empty;
            ErrorText = string.Join("\n", lines) + more;
        }
        else
        {
            ErrorText = string.Empty;
        }

        OnPropertyChanged(nameof(IsActive));
    }

    private static string RunningText(TransferJob job, string verb, string files)
    {
        var parts = new List<string> { $"{verb} · {Format.Bytes(job.BytesDone)} of {Format.Bytes(job.BytesTotal)}", files };
        if (job.BytesPerSecond > 1)
        {
            parts.Add($"{Format.Bytes((long)job.BytesPerSecond)}/s");
        }

        if (job.Remaining is { } left)
        {
            parts.Add(Format.TimeLeft(left));
        }

        return string.Join(" · ", parts);
    }
}

/// <summary>
/// The Transfer Center panel and the status-bar summary. Polls running jobs four times a second
/// (only while something runs) and hands conflicts to the window one at a time.
/// </summary>
public sealed partial class TransferCenterViewModel : ObservableObject, IDisposable
{
    private readonly ITransferService _transfers;
    private readonly INotificationService _notifications;
    private readonly IFileOperationService _operations;
    private readonly ISettingsService _settings;
    private readonly IAppLogger _log;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;
    private readonly Queue<ConflictRequest> _conflicts = new();
    private bool _syncQueued;

    public TransferCenterViewModel(ITransferService transfers, INotificationService notifications, IFileOperationService operations, ISettingsService settings, IAppLogger log)
    {
        _transfers = transfers;
        _notifications = notifications;
        _operations = operations;
        _settings = settings;
        _log = log;
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Create the Transfer Center on the UI thread.");
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) => RefreshItems();
        SummaryText = string.Empty;

        _transfers.JobsChanged += OnJobsChanged;
        _transfers.ConflictRaised += OnConflictRaised;
        _transfers.JobStopped += OnJobStopped;
        Sync();
    }

    /// <summary>Raised on the UI thread when a conflict is waiting; call <see cref="TakeConflict"/>.</summary>
    public event EventHandler? ConflictsPending;

    /// <summary>Raised on the UI thread when the panel should open (command or shortcut).</summary>
    public event EventHandler? OpenRequested;

    public ObservableCollection<TransferItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasActive { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; } = true;

    [ObservableProperty]
    public partial bool HasFinished { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; }

    [ObservableProperty]
    public partial double SummaryProgress { get; set; }

    [ObservableProperty]
    public partial bool SummaryIndeterminate { get; set; }

    [ObservableProperty]
    public partial int ActiveCount { get; set; }

    [ObservableProperty]
    public partial bool NeedsAttention { get; set; }

    public bool Verify
    {
        get => _settings.Current.VerifyTransfers;
        set
        {
            if (_settings.Current.VerifyTransfers != value)
            {
                _settings.Current.VerifyTransfers = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public bool UseWindowsEngine
    {
        get => _settings.Current.UseWindowsCopyEngine;
        set
        {
            if (_settings.Current.UseWindowsCopyEngine != value)
            {
                _settings.Current.UseWindowsCopyEngine = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public void RequestOpen() => OpenRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Next unanswered conflict, or null. Conflicts of cancelled jobs are dropped.</summary>
    public ConflictRequest? TakeConflict()
    {
        while (_conflicts.Count > 0)
        {
            var next = _conflicts.Dequeue();
            if (!next.IsAnswered && next.Job.State == TransferState.WaitingForAnswer && next.Job.PendingConflict == next)
            {
                return next;
            }
        }

        return null;
    }

    public bool HasPendingConflicts => _conflicts.Count > 0;

    [RelayCommand]
    private void Pause(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _transfers.Pause(item.Job);
            item.Refresh();
        }
    }

    [RelayCommand]
    private void Resume(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _transfers.Resume(item.Job);
            item.Refresh();
        }
    }

    [RelayCommand]
    private void Cancel(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _transfers.Cancel(item.Job);
            item.Refresh();
        }
    }

    [RelayCommand]
    private void Retry(TransferItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (!_transfers.Retry(item.Job))
        {
            _notifications.Show("Can’t retry this transfer", "Another NEXUS Explorer window took it over, or it is still running.", NotificationSeverity.Warning);
        }

        item.Refresh();
    }

    [RelayCommand]
    private void StartNow(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _transfers.StartNow(item.Job);
        }
    }

    [RelayCommand]
    private void MoveToFront(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _transfers.MoveToFront(item.Job);
        }
    }

    [RelayCommand]
    private void Remove(TransferItemViewModel? item)
    {
        if (item is not null)
        {
            _transfers.Remove(item.Job);
        }
    }

    [RelayCommand]
    private void ClearFinished() => _transfers.ClearFinished();

    [RelayCommand]
    private void PauseAll()
    {
        foreach (var item in Items.Where(i => i.CanPause))
        {
            _transfers.Pause(item.Job);
        }

        RefreshItems();
    }

    [RelayCommand]
    private void ResumeAll()
    {
        foreach (var item in Items.Where(i => i.CanResume))
        {
            _transfers.Resume(item.Job);
        }

        RefreshItems();
    }

    /// <summary>
    /// Items refused with "access denied" go through the Windows copy engine, which can ask for
    /// administrator permission. Windows shows its own dialogs, including for conflicts.
    /// </summary>
    [RelayCommand]
    private async Task RetryWithWindowsAsync(TransferItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var job = item.Job;
        var groups = job.Errors
            .Where(e => e.CanRetryWithWindows && (File.Exists(e.Path) || Directory.Exists(e.Path)))
            .Select(e => (e.Path, Target: TargetFolderFor(job, e.Path)))
            .Where(e => e.Target is not null)
            .GroupBy(e => e.Target!, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (groups.Count == 0)
        {
            _notifications.Show("Nothing to retry", "The items that were refused are no longer there.", NotificationSeverity.Informational);
            return;
        }

        foreach (var group in groups)
        {
            Directory.CreateDirectory(group.Key);
            var paths = group.Select(g => g.Path).ToList();
            var result = job.Kind == TransferKind.Move
                ? await _operations.MoveAsync(paths, group.Key)
                : await _operations.CopyAsync(paths, group.Key);
            if (!result.Succeeded && !result.Cancelled)
            {
                _notifications.Show("Windows couldn’t finish it either", result.Error ?? "Unknown error.", NotificationSeverity.Error);
                return;
            }
        }

        _log.Info($"Transfer {job.Id}: refused items handed to the Windows copy engine.");
    }

    /// <summary>Where a source item (top-level or inside a copied folder) belongs at the destination.</summary>
    internal static string? TargetFolderFor(TransferJob job, string path)
    {
        foreach (var root in job.Sources.Select(Path.TrimEndingDirectorySeparator))
        {
            if (string.Equals(root, path, StringComparison.OrdinalIgnoreCase))
            {
                return job.Destination;
            }

            if (SearchScope.IsSameOrInside(path, root) && Path.GetDirectoryName(root) is { } rootParent)
            {
                var relative = Path.GetRelativePath(rootParent, Path.GetDirectoryName(path)!);
                return Path.Combine(job.Destination, relative);
            }
        }

        return null;
    }

    public void Dispose()
    {
        _timer.Stop();
        _transfers.JobsChanged -= OnJobsChanged;
        _transfers.ConflictRaised -= OnConflictRaised;
        _transfers.JobStopped -= OnJobStopped;
    }

    // ----- Events from the workers ---------------------------------------------------------------

    private void OnJobsChanged(object? sender, EventArgs e)
    {
        lock (_conflicts)
        {
            if (_syncQueued)
            {
                return;
            }

            _syncQueued = true;
        }

        _dispatcher.TryEnqueue(() =>
        {
            lock (_conflicts)
            {
                _syncQueued = false;
            }

            Sync();
        });
    }

    private void OnConflictRaised(object? sender, ConflictRequest request) => _dispatcher.TryEnqueue(() =>
    {
        _conflicts.Enqueue(request);
        RefreshItems();
        ConflictsPending?.Invoke(this, EventArgs.Empty);
    });

    private void OnJobStopped(object? sender, TransferJob job) => _dispatcher.TryEnqueue(() =>
    {
        var title = job.Title;
        switch (job.State)
        {
            case TransferState.Completed:
                _notifications.Show(job.Kind == TransferKind.Copy ? "Copy finished" : "Move finished",
                    $"{title}: {Format.Count(job.FilesDone, "item")}{(job.FilesSkipped > 0 ? $", {job.FilesSkipped:N0} skipped" : string.Empty)}.",
                    NotificationSeverity.Success);
                break;
            case TransferState.CompletedWithErrors:
                _notifications.Show("Finished with problems",
                    $"{title}: {Format.Count(job.Errors.Count, "item")} could not be transferred. Open the Transfer Center (Ctrl+Shift+J) for details.",
                    NotificationSeverity.Warning);
                break;
            case TransferState.Failed:
                _notifications.Show(job.Kind == TransferKind.Copy ? "Copy failed" : "Move failed", $"{title}: {job.Message}", NotificationSeverity.Error);
                break;
            case TransferState.Interrupted:
                _notifications.Show("Transfer interrupted", $"{title}: {job.Message}", NotificationSeverity.Warning);
                break;
        }

        Sync();
    });

    // ----- List upkeep ---------------------------------------------------------------------------

    private void Sync()
    {
        var jobs = _transfers.Jobs;

        // Running and waiting transfers on top (in queue order), then the rest, newest first.
        var ordered = jobs
            .OrderBy(j => j.State == TransferState.Queued || j.State.IsActive() ? 0 : 1)
            .ThenBy(j => j.State.IsActive() ? 0 : 1)
            .ThenByDescending(j => j.State == TransferState.Queued ? j.Priority : 0)
            .ThenBy(j => j.State == TransferState.Queued ? j.Created.Ticks : -j.Created.Ticks)
            .ToList();

        var existing = Items.ToDictionary(i => i.Job);
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!ordered.Contains(Items[i].Job))
            {
                Items.RemoveAt(i);
            }
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var job = ordered[i];
            if (existing.TryGetValue(job, out var item))
            {
                var at = Items.IndexOf(item);
                if (at != i)
                {
                    Items.Move(at, i);
                }
            }
            else
            {
                Items.Insert(i, new TransferItemViewModel(job));
            }
        }

        RefreshItems();
    }

    private void RefreshItems()
    {
        foreach (var item in Items)
        {
            item.Refresh();
        }

        var active = Items.Where(i => i.IsActive).ToList();
        ActiveCount = active.Count;
        HasActive = active.Count > 0;
        IsEmpty = Items.Count == 0;
        HasFinished = Items.Any(i => i.Job.State.IsFinished());
        NeedsAttention = active.Any(i => i.IsPausedOrWaiting) || Items.Any(i => i.Job.State == TransferState.Interrupted);

        if (active.Count == 0)
        {
            SummaryText = string.Empty;
            SummaryProgress = 0;
            SummaryIndeterminate = false;
            _timer.Stop();
            return;
        }

        long done = 0, total = 0;
        foreach (var item in active)
        {
            done += item.Job.BytesDone;
            total += item.Job.BytesTotal;
        }

        SummaryIndeterminate = total == 0;
        SummaryProgress = total > 0 ? Math.Clamp(100.0 * done / total, 0, 100) : 0;
        var waiting = active.FirstOrDefault(i => i.Job.State == TransferState.WaitingForAnswer);
        var paused = active.FirstOrDefault(i => i.Job.State == TransferState.Paused);
        SummaryText = waiting is not null ? "Transfer waiting for your answer"
            : paused?.Job.Message is { } why ? why
            : active.Count == 1 ? $"{active[0].Title} · {SummaryProgress:0}%"
            : $"{Format.Count(active.Count, "transfer")} · {SummaryProgress:0}%";

        if (!_timer.IsRunning)
        {
            _timer.Start();
        }
    }
}
