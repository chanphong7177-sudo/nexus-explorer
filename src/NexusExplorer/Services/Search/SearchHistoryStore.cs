using System.Globalization;

namespace NexusExplorer.Services.Search;

/// <summary>A search the user ran. <see cref="Scope"/> is the encoded scope (see <see cref="SearchScope"/>).</summary>
public sealed record SearchHistoryEntry(string Query, string Scope, int UseCount, DateTimeOffset LastUsed);

/// <summary>A search the user named and kept.</summary>
public sealed record SavedSearch(long Id, string Name, string Query, string Scope, DateTimeOffset Created);

/// <summary>Search history and saved searches, kept in the local database only.</summary>
public interface ISearchHistoryStore
{
    /// <summary>Raised (on a background thread) when history or saved searches change.</summary>
    event EventHandler? Changed;

    Task RecordAsync(string query, string scope, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SearchHistoryEntry>> GetHistoryAsync(int limit, CancellationToken cancellationToken = default);
    Task RemoveHistoryAsync(string query, string scope, CancellationToken cancellationToken = default);
    Task ClearHistoryAsync(CancellationToken cancellationToken = default);

    Task<SavedSearch> SaveAsync(string name, string query, string scope, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SavedSearch>> GetSavedAsync(CancellationToken cancellationToken = default);
    Task RenameSavedAsync(long id, string name, CancellationToken cancellationToken = default);
    Task DeleteSavedAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Latest snapshot, refreshed after every change (for synchronous UI such as the command list).</summary>
    IReadOnlyList<SavedSearch> SavedSnapshot { get; }
}

public sealed class SearchHistoryStore(INexusDatabase database) : ISearchHistoryStore
{
    /// <summary>Most history entries kept; older ones are dropped.</summary>
    public const int MaxHistory = 100;

    private IReadOnlyList<SavedSearch> _saved = [];

    public event EventHandler? Changed;

    public IReadOnlyList<SavedSearch> SavedSnapshot => _saved;

    public async Task RecordAsync(string query, string scope, CancellationToken cancellationToken = default)
    {
        query = query.Trim();
        if (query.Length == 0)
        {
            return;
        }

        await RunAsync(command =>
        {
            command.CommandText = $"""
                INSERT INTO search_history (query, scope, use_count, last_used_utc) VALUES ($q, $s, 1, $now)
                ON CONFLICT(query, scope) DO UPDATE SET use_count = use_count + 1, last_used_utc = excluded.last_used_utc;
                DELETE FROM search_history WHERE id NOT IN (SELECT id FROM search_history ORDER BY last_used_utc DESC LIMIT {MaxHistory});
                """;
            command.Parameters.AddWithValue("$q", query);
            command.Parameters.AddWithValue("$s", scope);
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task<IReadOnlyList<SearchHistoryEntry>> GetHistoryAsync(int limit, CancellationToken cancellationToken = default) =>
        QueryAsync<SearchHistoryEntry>(command =>
        {
            command.CommandText = "SELECT query, scope, use_count, last_used_utc FROM search_history ORDER BY last_used_utc DESC LIMIT $limit;";
            command.Parameters.AddWithValue("$limit", limit);
        }, r => new SearchHistoryEntry(r.GetString(0), r.GetString(1), r.GetInt32(2), Parse(r.GetString(3))), cancellationToken);

    public async Task RemoveHistoryAsync(string query, string scope, CancellationToken cancellationToken = default)
    {
        await RunAsync(command =>
        {
            command.CommandText = "DELETE FROM search_history WHERE query = $q AND scope = $s;";
            command.Parameters.AddWithValue("$q", query);
            command.Parameters.AddWithValue("$s", scope);
            command.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(command =>
        {
            command.CommandText = "DELETE FROM search_history;";
            command.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<SavedSearch> SaveAsync(string name, string query, string scope, CancellationToken cancellationToken = default)
    {
        name = string.IsNullOrWhiteSpace(name) ? query.Trim() : name.Trim();
        var created = DateTimeOffset.UtcNow;
        long id = 0;
        await RunAsync(command =>
        {
            command.CommandText = "INSERT INTO saved_searches (name, query, scope, created_utc) VALUES ($n, $q, $s, $now); SELECT last_insert_rowid();";
            command.Parameters.AddWithValue("$n", name);
            command.Parameters.AddWithValue("$q", query.Trim());
            command.Parameters.AddWithValue("$s", scope);
            command.Parameters.AddWithValue("$now", created.ToString("O", CultureInfo.InvariantCulture));
            id = (long)(command.ExecuteScalar() ?? 0L);
        }, cancellationToken).ConfigureAwait(false);
        await RefreshSavedAsync(cancellationToken).ConfigureAwait(false);
        return new SavedSearch(id, name, query.Trim(), scope, created);
    }

    public async Task<IReadOnlyList<SavedSearch>> GetSavedAsync(CancellationToken cancellationToken = default)
    {
        await RefreshSavedAsync(cancellationToken, raise: false).ConfigureAwait(false);
        return _saved;
    }

    public async Task RenameSavedAsync(long id, string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await RunAsync(command =>
        {
            command.CommandText = "UPDATE saved_searches SET name = $n WHERE id = $id;";
            command.Parameters.AddWithValue("$n", name.Trim());
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
        await RefreshSavedAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteSavedAsync(long id, CancellationToken cancellationToken = default)
    {
        await RunAsync(command =>
        {
            command.CommandText = "DELETE FROM saved_searches WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
        await RefreshSavedAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RefreshSavedAsync(CancellationToken cancellationToken, bool raise = true)
    {
        _saved = await QueryAsync<SavedSearch>(
            command => command.CommandText = "SELECT id, name, query, scope, created_utc FROM saved_searches ORDER BY name COLLATE NOCASE;",
            r => new SavedSearch(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), Parse(r.GetString(4))),
            cancellationToken).ConfigureAwait(false);
        if (raise)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value : DateTimeOffset.MinValue;

    private async Task RunAsync(Action<Microsoft.Data.Sqlite.SqliteCommand> action, CancellationToken cancellationToken)
    {
        await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await Task.Run(() =>
        {
            using var connection = database.Open();
            using var command = connection.CreateCommand();
            action(command);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(Action<Microsoft.Data.Sqlite.SqliteCommand> prepare, Func<Microsoft.Data.Sqlite.SqliteDataReader, T> map, CancellationToken cancellationToken)
    {
        await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<T>>(() =>
        {
            using var connection = database.Open();
            using var command = connection.CreateCommand();
            prepare(command);
            using var reader = command.ExecuteReader();
            var list = new List<T>();
            while (reader.Read())
            {
                list.Add(map(reader));
            }

            return list;
        }, cancellationToken).ConfigureAwait(false);
    }
}
