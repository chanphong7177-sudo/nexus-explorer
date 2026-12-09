using Microsoft.UI.Dispatching;

namespace NexusExplorer.ViewModels;

/// <summary>One line of the history list.</summary>
public sealed partial class HistoryItemViewModel(OperationRecord record) : ObservableObject
{
    public OperationRecord Record { get; } = record;

    public string Title => Record.Title;

    public string WhenText => Format.Relative(Record.Created);

    public string Glyph => Record.Kind switch
    {
        OperationKind.Copy => "",
        OperationKind.Move => "",
        OperationKind.Rename or OperationKind.BatchRename => "",
        OperationKind.Recycle => "",
        OperationKind.DeletePermanently => "",
        OperationKind.NewFolder => "",
        OperationKind.NewFile => "",
        _ => "",
    };

    public string StateText => Record.State switch
    {
        OperationState.Undone => "Undone",
        OperationState.PartlyUndone => "Partly undone",
        OperationState.NotUndoable => "Can’t be undone",
        _ => string.Empty,
    };

    public bool CanUndo => Record.CanUndo;

    public string MessageText => Record.Message ?? string.Empty;

    public bool HasMessage => !string.IsNullOrEmpty(Record.Message);

    public void Refresh()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(MessageText));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(WhenText));
    }
}

/// <summary>
/// The history panel and Ctrl+Z. Undo is always for one recorded operation, and it never overwrites
/// or permanently deletes anything (see <see cref="IUndoService"/>).
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly IOperationHistory _history;
    private readonly IUndoService _undo;
    private readonly INotificationService _notifications;
    private readonly DispatcherQueue _dispatcher;
    private bool _reloadQueued;
    private bool _undoing;

    public HistoryViewModel(IOperationHistory history, IUndoService undo, INotificationService notifications)
    {
        _history = history;
        _undo = undo;
        _notifications = notifications;
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Create the history on the UI thread.");
        _history.Changed += (_, _) => QueueReload();
        QueueReload();
    }

    public ObservableCollection<HistoryItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial bool IsEmpty { get; set; } = true;

    /// <summary>"Undo Rename “a.txt” to “b.txt”", for menus and tooltips.</summary>
    [ObservableProperty]
    public partial string UndoText { get; set; } = "Nothing to undo";

    public HistoryItemViewModel? LatestUndoable => Items.FirstOrDefault(i => i.CanUndo);

    public Task ReloadAsync() => LoadAsync();

    /// <summary>Undoes the most recent operation that can still be undone (Ctrl+Z).</summary>
    public async Task UndoLatestAsync()
    {
        if (Items.Count == 0)
        {
            await LoadAsync();
        }

        if (LatestUndoable is { } latest)
        {
            await UndoAsync(latest);
        }
        else
        {
            _notifications.Show("Nothing to undo", "No recent file operation can be undone.", NotificationSeverity.Informational);
        }
    }

    [RelayCommand]
    private async Task UndoAsync(HistoryItemViewModel? item)
    {
        if (item is null || !item.CanUndo || _undoing)
        {
            return;
        }

        _undoing = true;
        try
        {
            var result = await _undo.UndoAsync(item.Record);
            item.Refresh();
            switch (result.State)
            {
                case OperationState.Undone:
                    _notifications.Show("Undone", item.Title + (item.HasMessage ? $". {item.MessageText}" : "."), NotificationSeverity.Success);
                    break;
                case OperationState.PartlyUndone:
                    _notifications.Show("Partly undone", result.Message, NotificationSeverity.Warning);
                    break;
                default:
                    _notifications.Show("Couldn’t undo", result.Message, NotificationSeverity.Warning);
                    break;
            }

            UpdateUndoText();
        }
        finally
        {
            _undoing = false;
        }
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        await _history.ClearAsync();
    }

    private void QueueReload()
    {
        if (_reloadQueued)
        {
            return;
        }

        _reloadQueued = true;
        _dispatcher.TryEnqueue(async () =>
        {
            _reloadQueued = false;
            await LoadAsync();
        });
    }

    private async Task LoadAsync()
    {
        var records = await _history.GetRecentAsync(150);
        Items.Clear();
        foreach (var record in records)
        {
            Items.Add(new HistoryItemViewModel(record));
        }

        IsEmpty = Items.Count == 0;
        UpdateUndoText();
    }

    private void UpdateUndoText()
    {
        UndoText = LatestUndoable is { } latest ? $"Undo: {latest.Title}" : "Nothing to undo";
        OnPropertyChanged(nameof(LatestUndoable));
    }
}
