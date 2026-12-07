using System.Globalization;
using Microsoft.Data.Sqlite;

namespace NexusExplorer.Services.Data;

/// <summary>
/// SQLite implementation of <see cref="IMetadataStore"/>. Database: %LocalAppData%\NexusExplorer\nexus.db.
/// All queries run on the thread pool; a semaphore serializes writes. Schema changes go through
/// <see cref="Migrations"/> keyed by <c>PRAGMA user_version</c>.
/// </summary>
public sealed class SqliteMetadataStore(IAppLogger log) : IMetadataStore
{
    private static readonly string[] Migrations =
    [
        // v1: favorites + recent locations
        """
        CREATE TABLE IF NOT EXISTS favorites (
            location_key TEXT PRIMARY KEY COLLATE NOCASE,
            title        TEXT NOT NULL,
            kind         INTEGER NOT NULL,
            glyph        TEXT NOT NULL,
            path         TEXT,
            sort_order   INTEGER NOT NULL DEFAULT 0,
            added_utc    TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS recent_locations (
            location_key     TEXT PRIMARY KEY COLLATE NOCASE,
            title            TEXT NOT NULL,
            kind             INTEGER NOT NULL,
            glyph            TEXT NOT NULL,
            path             TEXT,
            visit_count      INTEGER NOT NULL DEFAULT 1,
            last_visited_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_recent_last_visited ON recent_locations (last_visited_utc DESC);
        """,
    ];

    private const int MaxRecent = 200;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _favoriteKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = AppPaths.DatabaseFile,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true,
    }.ToString();

    private Task? _initialization;

    public event EventHandler? FavoritesChanged;
    public event EventHandler? RecentChanged;

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        _initialization ??= Task.Run(InitializeCore, cancellationToken);

    public bool IsFavorite(string locationKey)
    {
        lock (_favoriteKeys)
        {
            return _favoriteKeys.Contains(locationKey);
        }
    }

    public Task<IReadOnlyList<StoredLocation>> GetFavoritesAsync(CancellationToken cancellationToken = default) =>
        QueryAsync(
            "SELECT location_key, title, kind, glyph, path, added_utc, 1 FROM favorites ORDER BY sort_order, title COLLATE NOCASE",
            null,
            cancellationToken);

    public async Task AddFavoriteAsync(Location location, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(
            """
            INSERT INTO favorites (location_key, title, kind, glyph, path, sort_order, added_utc)
            VALUES ($key, $title, $kind, $glyph, $path, (SELECT COALESCE(MAX(sort_order), 0) + 1 FROM favorites), $now)
            ON CONFLICT(location_key) DO UPDATE SET title = excluded.title, glyph = excluded.glyph;
            """,
            cmd => BindLocation(cmd, location),
            cancellationToken).ConfigureAwait(false);
        lock (_favoriteKeys)
        {
            _favoriteKeys.Add(location.Key);
        }

        FavoritesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemoveFavoriteAsync(string locationKey, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync("DELETE FROM favorites WHERE location_key = $key;", cmd => cmd.Parameters.AddWithValue("$key", locationKey), cancellationToken)
            .ConfigureAwait(false);
        lock (_favoriteKeys)
        {
            _favoriteKeys.Remove(locationKey);
        }

        FavoritesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RecordVisitAsync(Location location, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(
            $"""
            INSERT INTO recent_locations (location_key, title, kind, glyph, path, visit_count, last_visited_utc)
            VALUES ($key, $title, $kind, $glyph, $path, 1, $now)
            ON CONFLICT(location_key) DO UPDATE SET
                title = excluded.title,
                glyph = excluded.glyph,
                visit_count = visit_count + 1,
                last_visited_utc = excluded.last_visited_utc;
            DELETE FROM recent_locations WHERE location_key NOT IN (
                SELECT location_key FROM recent_locations ORDER BY last_visited_utc DESC LIMIT {MaxRecent});
            """,
            cmd => BindLocation(cmd, location),
            cancellationToken).ConfigureAwait(false);
        RecentChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<IReadOnlyList<StoredLocation>> GetRecentAsync(int limit, CancellationToken cancellationToken = default) =>
        QueryAsync(
            "SELECT location_key, title, kind, glyph, path, last_visited_utc, visit_count FROM recent_locations ORDER BY last_visited_utc DESC LIMIT $limit",
            cmd => cmd.Parameters.AddWithValue("$limit", limit),
            cancellationToken);

    public async Task RemoveRecentAsync(string locationKey, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync("DELETE FROM recent_locations WHERE location_key = $key;", cmd => cmd.Parameters.AddWithValue("$key", locationKey), cancellationToken)
            .ConfigureAwait(false);
        RecentChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearRecentAsync(CancellationToken cancellationToken = default)
    {
        await ExecuteAsync("DELETE FROM recent_locations;", null, cancellationToken).ConfigureAwait(false);
        RecentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InitializeCore()
    {
        AppPaths.EnsureCreated();
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        }

        long version;
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "PRAGMA user_version;";
            version = (long)(read.ExecuteScalar() ?? 0L);
        }

        for (var i = (int)version; i < Migrations.Length; i++)
        {
            using var transaction = connection.BeginTransaction();
            using var migrate = connection.CreateCommand();
            migrate.Transaction = transaction;
            migrate.CommandText = Migrations[i] + $"\nPRAGMA user_version = {i + 1};";
            migrate.ExecuteNonQuery();
            transaction.Commit();
            log.Info($"Metadata database migrated to schema v{i + 1}.");
        }

        using var keys = connection.CreateCommand();
        keys.CommandText = "SELECT location_key FROM favorites;";
        using var reader = keys.ExecuteReader();
        lock (_favoriteKeys)
        {
            _favoriteKeys.Clear();
            while (reader.Read())
            {
                _favoriteKeys.Add(reader.GetString(0));
            }
        }
    }

    private async Task ExecuteAsync(string sql, Action<SqliteCommand>? bind, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var connection = new SqliteConnection(_connectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                bind?.Invoke(command);
                command.ExecuteNonQuery();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<StoredLocation>> QueryAsync(string sql, Action<SqliteCommand>? bind, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<StoredLocation>>(() =>
        {
            var result = new List<StoredLocation>();
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            bind?.Invoke(command);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var location = new Location(
                    reader.GetString(0),
                    (LocationKind)reader.GetInt32(2),
                    reader.GetString(1),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4));
                var timestamp = DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                result.Add(new StoredLocation(location, timestamp, reader.GetInt32(6)));
            }

            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void BindLocation(SqliteCommand command, Location location)
    {
        command.Parameters.AddWithValue("$key", location.Key);
        command.Parameters.AddWithValue("$title", location.Title);
        command.Parameters.AddWithValue("$kind", (int)location.Kind);
        command.Parameters.AddWithValue("$glyph", location.Glyph);
        command.Parameters.AddWithValue("$path", (object?)location.Path ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
    }
}
