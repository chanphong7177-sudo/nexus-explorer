using Microsoft.Data.Sqlite;

namespace NexusExplorer.Services.Data;

/// <summary>
/// The app's local SQLite database (%LocalAppData%\NexusExplorer\nexus.db): favorites, recent places,
/// search history, saved searches, file operation history and transfer history. Every store shares it.
/// Schema changes are numbered migrations keyed by <c>PRAGMA user_version</c>; a migration only ever adds.
/// </summary>
public interface INexusDatabase
{
    string FilePath { get; }

    /// <summary>Creates the file and runs pending migrations once. Safe to call many times.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>Opens a pooled connection (after <see cref="InitializeAsync"/>).</summary>
    SqliteConnection Open();
}

public sealed class NexusDatabase : INexusDatabase
{
    /// <summary>All schema versions in order. Index i upgrades from version i to i + 1.</summary>
    internal static readonly string[] Migrations =
    [
        // v1 (0.1): favorites + recent locations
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

        // v2 (0.9.0): search history + saved searches
        """
        CREATE TABLE IF NOT EXISTS search_history (
            id           INTEGER PRIMARY KEY,
            query        TEXT NOT NULL,
            scope        TEXT NOT NULL DEFAULT '',
            use_count    INTEGER NOT NULL DEFAULT 1,
            last_used_utc TEXT NOT NULL,
            UNIQUE (query, scope)
        );
        CREATE INDEX IF NOT EXISTS ix_search_history_used ON search_history (last_used_utc DESC);
        CREATE TABLE IF NOT EXISTS saved_searches (
            id          INTEGER PRIMARY KEY,
            name        TEXT NOT NULL,
            query       TEXT NOT NULL,
            scope       TEXT NOT NULL DEFAULT '',
            created_utc TEXT NOT NULL
        );
        """,

        // v3 (0.9.0): Transfer Center queue and recent transfers
        """
        CREATE TABLE IF NOT EXISTS transfers (
            id            INTEGER PRIMARY KEY,
            kind          INTEGER NOT NULL,
            sources       TEXT NOT NULL,
            destination   TEXT NOT NULL,
            verify        INTEGER NOT NULL DEFAULT 0,
            state         INTEGER NOT NULL,
            created_utc   TEXT NOT NULL,
            started_utc   TEXT,
            finished_utc  TEXT,
            files_total   INTEGER NOT NULL DEFAULT 0,
            files_done    INTEGER NOT NULL DEFAULT 0,
            files_skipped INTEGER NOT NULL DEFAULT 0,
            bytes_total   INTEGER NOT NULL DEFAULT 0,
            bytes_done    INTEGER NOT NULL DEFAULT 0,
            temp_path     TEXT,
            message       TEXT,
            errors        TEXT NOT NULL DEFAULT '[]',
            owner         TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_transfers_created ON transfers (created_utc DESC);
        """,

        // v4 (0.9.0): operation history for undo
        """
        CREATE TABLE IF NOT EXISTS operations (
            id          INTEGER PRIMARY KEY,
            kind        INTEGER NOT NULL,
            title       TEXT NOT NULL,
            started_utc TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            items       TEXT NOT NULL,
            state       INTEGER NOT NULL,
            message     TEXT
        );
        """,
    ];

    private readonly IAppLogger _log;
    private readonly string _connectionString;
    private readonly object _gate = new();
    private Task? _initialization;

    public NexusDatabase(string filePath, IAppLogger log)
    {
        FilePath = filePath;
        _log = log;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string FilePath { get; }

    public int SchemaVersion => Migrations.Length;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return _initialization ??= Task.Run(InitializeCore, CancellationToken.None);
        }
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private void InitializeCore()
    {
        if (Path.GetDirectoryName(FilePath) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }

        using var connection = Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL;";
            pragma.ExecuteNonQuery();
        }

        long version;
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "PRAGMA user_version;";
            version = (long)(read.ExecuteScalar() ?? 0L);
        }

        if (version > Migrations.Length)
        {
            // A newer NEXUS Explorer wrote this file. Its tables are a superset; keep going without touching the schema.
            _log.Warn($"Database {FilePath} has schema v{version}, newer than this build (v{Migrations.Length}).");
            return;
        }

        for (var i = (int)version; i < Migrations.Length; i++)
        {
            using var transaction = connection.BeginTransaction();
            using var migrate = connection.CreateCommand();
            migrate.Transaction = transaction;
            migrate.CommandText = Migrations[i] + $"\nPRAGMA user_version = {i + 1};";
            migrate.ExecuteNonQuery();
            transaction.Commit();
            _log.Info($"Database migrated to schema v{i + 1}.");
        }
    }
}
