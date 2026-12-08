namespace NexusExplorer.ViewModels;

/// <summary>One line of the Command Center: a group header or a command.</summary>
public sealed class PaletteRow
{
    public bool IsHeader { get; init; }
    public string HeaderText { get; init; } = string.Empty;
    public CommandMatch? Match { get; init; }

    public bool IsCommand => !IsHeader;
    public string Title => Match?.Command.Title ?? string.Empty;
    public string Glyph => Match?.Command.Glyph ?? string.Empty;
    public string Category => Match?.Command.Category ?? string.Empty;
    public bool IsEnabled => Match?.IsEnabled ?? false;
    public bool IsDestructive => Match?.Command.IsDestructive ?? false;
    public string Shortcut { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;

    /// <summary>The description, or why the command can't run right now.</summary>
    public string Detail => Match is null
        ? string.Empty
        : Match.DisabledReason ?? Match.Command.Description;

    public bool HasShortcut => Shortcut.Length > 0;
    public bool HasState => State.Length > 0;
    public bool HasDetail => Detail.Length > 0;
    public double RowOpacity => IsEnabled ? 1.0 : 0.5;

    public string AutomationName => Match is null
        ? HeaderText
        : $"{Title}{(HasShortcut ? $", {Shortcut}" : string.Empty)}{(IsEnabled ? string.Empty : $", unavailable: {Match.DisabledReason}")}";
}

/// <summary>
/// State of the Command Center: query, filtered rows and the keyboard selection. Rows are rebuilt
/// from <see cref="ICommandRegistry.Search"/> on every keystroke; availability is evaluated when the
/// Command Center opens, because the app state cannot change while it is open.
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private readonly ICommandRegistry _registry;
    private readonly IShortcutService _shortcuts;

    public CommandPaletteViewModel(ICommandRegistry registry, IShortcutService shortcuts)
    {
        _registry = registry;
        _shortcuts = shortcuts;
        Query = string.Empty;
        StatusText = string.Empty;
    }

    public ObservableCollection<PaletteRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; }

    [ObservableProperty]
    public partial int SelectedIndex { get; set; } = -1;

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public PaletteRow? SelectedRow => SelectedIndex >= 0 && SelectedIndex < Rows.Count ? Rows[SelectedIndex] : null;

    /// <summary>Clears the query and lists every command (recent first).</summary>
    public void Reset()
    {
        if (Query.Length > 0)
        {
            Query = string.Empty; // triggers Refresh
        }
        else
        {
            Refresh();
        }
    }

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnSelectedIndexChanged(int value) => OnPropertyChanged(nameof(SelectedRow));

    public void Refresh()
    {
        var matches = _registry.Search(Query);
        Rows.Clear();
        var hasQuery = !string.IsNullOrWhiteSpace(Query);

        if (hasQuery)
        {
            foreach (var match in matches)
            {
                Rows.Add(Row(match));
            }
        }
        else
        {
            var recent = matches.Where(m => m.IsRecent).ToList();
            if (recent.Count > 0)
            {
                Rows.Add(new PaletteRow { IsHeader = true, HeaderText = "Recently used" });
                foreach (var match in recent)
                {
                    Rows.Add(Row(match));
                }
            }

            foreach (var group in matches.Where(m => !m.IsRecent).GroupBy(m => m.Command.Category))
            {
                Rows.Add(new PaletteRow { IsHeader = true, HeaderText = group.Key });
                foreach (var match in group)
                {
                    Rows.Add(Row(match));
                }
            }
        }

        var count = matches.Count;
        IsEmpty = count == 0;
        StatusText = count == 0
            ? $"No commands match “{Query.Trim()}”."
            : hasQuery ? $"{count:N0} {(count == 1 ? "command" : "commands")}" : $"{count:N0} commands";

        // Select the first command that can run (or the first command at all).
        var firstEnabled = -1;
        var firstCommand = -1;
        for (var i = 0; i < Rows.Count && firstEnabled < 0; i++)
        {
            if (!Rows[i].IsCommand)
            {
                continue;
            }

            firstCommand = firstCommand < 0 ? i : firstCommand;
            if (Rows[i].IsEnabled)
            {
                firstEnabled = i;
            }
        }

        SelectedIndex = firstEnabled >= 0 ? firstEnabled : firstCommand;
    }

    /// <summary>Moves the keyboard selection by <paramref name="delta"/> command rows, skipping headers; wraps at the ends for single steps.</summary>
    public void MoveSelection(int delta)
    {
        var commandIndexes = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].IsCommand).ToList();
        if (commandIndexes.Count == 0)
        {
            SelectedIndex = -1;
            return;
        }

        var position = commandIndexes.IndexOf(SelectedIndex);
        if (position < 0)
        {
            SelectedIndex = delta >= 0 ? commandIndexes[0] : commandIndexes[^1];
            return;
        }

        var target = position + delta;
        if (Math.Abs(delta) == 1)
        {
            target = (target + commandIndexes.Count) % commandIndexes.Count;
        }
        else
        {
            target = Math.Clamp(target, 0, commandIndexes.Count - 1);
        }

        SelectedIndex = commandIndexes[target];
    }

    public void SelectFirst() => MoveTo(first: true);

    public void SelectLast() => MoveTo(first: false);

    private void MoveTo(bool first)
    {
        var indexes = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].IsCommand).ToList();
        SelectedIndex = indexes.Count == 0 ? -1 : first ? indexes[0] : indexes[^1];
    }

    private PaletteRow Row(CommandMatch match) => new()
    {
        Match = match,
        Shortcut = _shortcuts.GetGestureText(match.Command.Id),
        State = match.Command.GetState() ?? string.Empty,
    };
}
