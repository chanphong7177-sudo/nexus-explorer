namespace NexusExplorer.Services.Commands;

/// <summary>Persists the ids of recently used commands (newest first).</summary>
public interface ICommandUsageStore
{
    IReadOnlyList<string> Load();
    void Save(IReadOnlyList<string> ids);
}

/// <summary>A command as the Command Center shows it, with its state evaluated for the current context.</summary>
public sealed record CommandMatch(AppCommand Command, int Score, string? DisabledReason, bool IsRecent)
{
    public bool IsEnabled => DisabledReason is null;
}

/// <summary>Outcome of <see cref="ICommandRegistry.ExecuteAsync"/>.</summary>
public enum CommandRunResult
{
    Ran,
    NotFound,
    Disabled,
    Failed,
}

/// <summary>
/// Single registry of application commands. The Command Center, keyboard shortcuts and menus
/// look commands up here by id, so every entry point runs the same code.
/// </summary>
public interface ICommandRegistry
{
    /// <summary>Raised after a command ran (successfully or not).</summary>
    event EventHandler<AppCommand>? Executed;

    /// <summary>Raised when a command threw. The registry has already logged it.</summary>
    event EventHandler<(AppCommand Command, Exception Error)>? Failed;

    IReadOnlyList<string> RecentIds { get; }

    /// <summary>Adds a command. A second registration with the same id replaces the first.</summary>
    void Register(AppCommand command);

    /// <summary>Adds a source of commands computed each time they are listed (drives, favorites).</summary>
    void RegisterProvider(Func<IEnumerable<AppCommand>> provider);

    AppCommand? Find(string id);

    /// <summary>All static and dynamic commands, including hidden ones.</summary>
    IReadOnlyList<AppCommand> GetAll();

    /// <summary>
    /// Visible palette commands matching <paramref name="query"/>, best first. With an empty query,
    /// recently used commands come first, then the rest by category.
    /// </summary>
    IReadOnlyList<CommandMatch> Search(string query, int maxResults = 200);

    /// <summary>
    /// Runs a command if it is visible and enabled. <paramref name="recordUse"/> adds it to the
    /// Command Center's "recently used" list (keyboard shortcuts pass false).
    /// </summary>
    Task<CommandRunResult> ExecuteAsync(string id, bool recordUse = true);
}

public sealed class CommandRegistry : ICommandRegistry
{
    public const int MaxRecent = 8;

    private readonly Dictionary<string, AppCommand> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];
    private readonly List<Func<IEnumerable<AppCommand>>> _providers = [];
    private readonly List<string> _recent;
    private readonly ICommandUsageStore _usage;
    private readonly IAppLogger _log;

    public CommandRegistry(ICommandUsageStore usage, IAppLogger log)
    {
        _usage = usage;
        _log = log;
        try
        {
            _recent = usage.Load().Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRecent).ToList();
        }
        catch (Exception ex)
        {
            log.Warn("Recently used commands could not be read.", ex);
            _recent = [];
        }
    }

    public event EventHandler<AppCommand>? Executed;
    public event EventHandler<(AppCommand Command, Exception Error)>? Failed;

    public IReadOnlyList<string> RecentIds => _recent;

    public void Register(AppCommand command)
    {
        if (!_commands.ContainsKey(command.Id))
        {
            _order.Add(command.Id);
        }

        _commands[command.Id] = command;
    }

    public void RegisterProvider(Func<IEnumerable<AppCommand>> provider) => _providers.Add(provider);

    public AppCommand? Find(string id)
    {
        if (_commands.TryGetValue(id, out var command))
        {
            return command;
        }

        return Dynamic().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<AppCommand> GetAll() => _order.Select(id => _commands[id]).Concat(Dynamic()).ToList();

    public IReadOnlyList<CommandMatch> Search(string query, int maxResults = 200)
    {
        query = query?.Trim() ?? string.Empty;
        var recentRank = _recent.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i, StringComparer.OrdinalIgnoreCase);
        var matches = new List<CommandMatch>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var command in GetAll())
        {
            if (!command.ShowInPalette || !seen.Add(command.Id) || !command.GetIsVisible())
            {
                continue;
            }

            if (FuzzyMatcher.ScoreCommand(query, command) is not { } score)
            {
                continue;
            }

            var isRecent = recentRank.TryGetValue(command.Id, out var rank);
            var reason = command.GetDisabledReason();
            if (query.Length > 0)
            {
                // Small nudges only: a recent command wins a tie, a disabled one loses it.
                if (isRecent)
                {
                    score += 20 - (rank * 2);
                }

                if (reason is not null)
                {
                    score -= 25;
                }
            }

            matches.Add(new CommandMatch(command, score, reason, isRecent));
        }

        IEnumerable<CommandMatch> ordered = query.Length > 0
            ? matches.OrderByDescending(m => m.Score).ThenBy(m => m.Command.Title, StringComparer.CurrentCultureIgnoreCase)
            : matches
                .OrderBy(m => m.IsRecent ? 0 : 1)
                .ThenBy(m => m.IsRecent ? recentRank[m.Command.Id] : 0)
                .ThenBy(m => CommandCategories.Rank(m.Command.Category))
                .ThenBy(m => _order.IndexOf(m.Command.Id) is var i && i >= 0 ? i : int.MaxValue)
                .ThenBy(m => m.Command.Title, StringComparer.CurrentCultureIgnoreCase);

        return ordered.Take(maxResults).ToList();
    }

    public async Task<CommandRunResult> ExecuteAsync(string id, bool recordUse = true)
    {
        if (Find(id) is not { } command || !command.GetIsVisible())
        {
            return CommandRunResult.NotFound;
        }

        if (command.GetDisabledReason() is not null)
        {
            return CommandRunResult.Disabled;
        }

        if (recordUse)
        {
            RecordUse(command.Id);
        }

        try
        {
            await command.Execute();
            Executed?.Invoke(this, command);
            return CommandRunResult.Ran;
        }
        catch (Exception ex)
        {
            _log.Error($"Command {command.Id} failed.", ex);
            Failed?.Invoke(this, (command, ex));
            return CommandRunResult.Failed;
        }
    }

    private void RecordUse(string id)
    {
        _recent.RemoveAll(r => string.Equals(r, id, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, id);
        if (_recent.Count > MaxRecent)
        {
            _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
        }

        try
        {
            _usage.Save(_recent.ToList());
        }
        catch (Exception ex)
        {
            _log.Warn("Recently used commands could not be saved.", ex);
        }
    }

    private IEnumerable<AppCommand> Dynamic()
    {
        foreach (var provider in _providers)
        {
            IEnumerable<AppCommand> items;
            try
            {
                items = provider().ToList();
            }
            catch (Exception ex)
            {
                _log.Warn("A command provider failed.", ex);
                continue;
            }

            foreach (var item in items)
            {
                yield return item;
            }
        }
    }
}
