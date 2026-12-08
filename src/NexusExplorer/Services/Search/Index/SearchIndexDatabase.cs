using System.Text;
using Microsoft.Data.Sqlite;

namespace NexusExplorer.Services.Search.Index;

public enum IndexRootState
{
    /// <summary>Added, first scan not finished yet.</summary>
    Pending = 0,
    Scanning = 1,
    Ready = 2,
    /// <summary>The folder or drive is not there right now (unplugged drive, offline share). Its entries are kept.</summary>
    Unavailable = 3,
    Error = 4,
}

public enum ContentState
{
    /// <summary>Folders and file types without a text reader.</summary>
    None = 0,
    Pending = 1,
    Indexed = 2,
    Failed = 3,
    /// <summary>Too large, online-only, or password protected.</summary>
    Skipped = 4,
}

/// <summary>A folder the user chose to index, with its current state.</summary>
public sealed record IndexedRoot(
    long Id,
    string Path,
    bool IncludeContent,
    DateTimeOffset Added,
    DateTimeOffset? LastScan,
    TimeSpan? LastScanDuration,
    IndexRootState State,
    string? Error,
    long EntryCount = 0,
    long ContentIndexed = 0,
    long ContentPending = 0)
{
    /// <summary>Searchable once a first scan finished, unless the drive is gone right now.</summary>
    public bool IsQueryable => LastScan is not null && State != IndexRootState.Unavailable;
}

/// <summary>One index row as stored (times in UTC).</summary>
public sealed record IndexHit(
    string Path,
    string Parent,
    string Name,
    bool IsFolder,
    long Size,
    DateTime CreatedUtc,
    DateTime ModifiedUtc,
    FileAttributes Attributes,
    string? Snippet);

internal sealed record IndexEntryStamp(long Id, string Name, bool IsFolder, long Size, long ModifiedTicks, long CreatedTicks, int Attributes, ContentState Content);

/// <summary>
/// SQLite storage of the search index (%LocalAppData%\NexusExplorer\index.db, separate from nexus.db so it
/// can be rebuilt or deleted on its own). File names and metadata go in <c>entries</c>; extracted text goes
/// in the FTS5 table <c>entry_text</c> (rowid = entries.id). Only paths, metadata and text of files in
/// locations the user added are stored, on this PC only.
/// </summary>
public sealed class SearchIndexDatabase
{
    internal static readonly string[] Migrations =
    [
        // v1 (0.9.0)
        """
        CREATE TABLE IF NOT EXISTS roots (
            id              INTEGER PRIMARY KEY,
            path            TEXT NOT NULL UNIQUE COLLATE NOCASE,
            include_content INTEGER NOT NULL DEFAULT 1,
            added_utc       INTEGER NOT NULL,
            last_scan_utc   INTEGER,
            last_scan_ms    INTEGER,
            state           INTEGER NOT NULL DEFAULT 0,
            error           TEXT
        );
        CREATE TABLE IF NOT EXISTS entries (
            id            INTEGER PRIMARY KEY,
            root_id       INTEGER NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
            path          TEXT NOT NULL UNIQUE COLLATE NOCASE,
            parent        TEXT NOT NULL COLLATE NOCASE,
            name          TEXT NOT NULL COLLATE NOCASE,
            ext           TEXT NOT NULL COLLATE NOCASE,
            is_dir        INTEGER NOT NULL,
            size          INTEGER NOT NULL,
            created_utc   INTEGER NOT NULL,
            modified_utc  INTEGER NOT NULL,
            attributes    INTEGER NOT NULL,
            content_state INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_entries_parent ON entries (parent);
        CREATE INDEX IF NOT EXISTS ix_entries_name ON entries (name);
        CREATE INDEX IF NOT EXISTS ix_entries_ext ON entries (ext);
        CREATE INDEX IF NOT EXISTS ix_entries_modified ON entries (modified_utc);
        CREATE INDEX IF NOT EXISTS ix_entries_size ON entries (size);
        CREATE INDEX IF NOT EXISTS ix_entries_content ON entries (root_id, content_state);
        CREATE VIRTUAL TABLE IF NOT EXISTS entry_text USING fts5 (body, tokenize = 'unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS entries_after_delete AFTER DELETE ON entries BEGIN
            DELETE FROM entry_text WHERE rowid = old.id;
        END;
        """,
    ];

    private readonly string _connectionString;
    private readonly object _initGate = new();
    private bool _initialized;

    public SearchIndexDatabase(string filePath)
    {
        FilePath = filePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string FilePath { get; }

    public SqliteConnection Open()
    {
        EnsureCreated();
        return OpenRaw();
    }

    private SqliteConnection OpenRaw()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 10000; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    public void EnsureCreated()
    {
        lock (_initGate)
        {
            if (_initialized)
            {
                return;
            }

            if (System.IO.Path.GetDirectoryName(FilePath) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }

            using var connection = OpenRaw();
            Execute(connection, "PRAGMA journal_mode = WAL;");
            var version = (long)(Scalar(connection, "PRAGMA user_version;") ?? 0L);
            for (var i = (int)version; i < Migrations.Length; i++)
            {
                using var transaction = connection.BeginTransaction();
                using var migrate = connection.CreateCommand();
                migrate.Transaction = transaction;
                migrate.CommandText = Migrations[i] + $"\nPRAGMA user_version = {i + 1};";
                migrate.ExecuteNonQuery();
                transaction.Commit();
            }

            _initialized = true;
        }
    }

    // ----- Roots ---------------------------------------------------------------------------------

    public IReadOnlyList<IndexedRoot> GetRoots(bool withCounts = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = withCounts
            ? """
              SELECT r.id, r.path, r.include_content, r.added_utc, r.last_scan_utc, r.last_scan_ms, r.state, r.error,
                     (SELECT count(*) FROM entries e WHERE e.root_id = r.id),
                     (SELECT count(*) FROM entries e WHERE e.root_id = r.id AND e.content_state = 2),
                     (SELECT count(*) FROM entries e WHERE e.root_id = r.id AND e.content_state = 1)
              FROM roots r ORDER BY r.path;
              """
            : "SELECT id, path, include_content, added_utc, last_scan_utc, last_scan_ms, state, error, 0, 0, 0 FROM roots ORDER BY path;";
        using var reader = command.ExecuteReader();
        var roots = new List<IndexedRoot>();
        while (reader.Read())
        {
            roots.Add(new IndexedRoot(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt64(2) != 0,
                new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero),
                reader.IsDBNull(4) ? null : new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero),
                reader.IsDBNull(5) ? null : TimeSpan.FromMilliseconds(reader.GetInt64(5)),
                (IndexRootState)reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.GetInt64(10)));
        }

        return roots;
    }

    public long AddRoot(string path, bool includeContent)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO roots (path, include_content, added_utc, state) VALUES ($p, $c, $now, 0)
            ON CONFLICT(path) DO UPDATE SET include_content = excluded.include_content;
            SELECT id FROM roots WHERE path = $p;
            """;
        command.Parameters.AddWithValue("$p", path);
        command.Parameters.AddWithValue("$c", includeContent ? 1 : 0);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Forgets a root and everything indexed under it. Files on disk are not touched.</summary>
    public void RemoveRoot(long rootId, CancellationToken cancellationToken = default)
    {
        using var connection = Open();
        // Delete in chunks so a huge root does not hold one giant transaction.
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var chunk = connection.CreateCommand();
            chunk.CommandText = "DELETE FROM entries WHERE id IN (SELECT id FROM entries WHERE root_id = $r LIMIT 5000);";
            chunk.Parameters.AddWithValue("$r", rootId);
            if (chunk.ExecuteNonQuery() == 0)
            {
                break;
            }
        }

        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM roots WHERE id = $r;";
        command.Parameters.AddWithValue("$r", rootId);
        command.ExecuteNonQuery();
    }

    /// <summary>Drops all entries of a root but keeps the root (for a rebuild).</summary>
    public void ClearRoot(long rootId, CancellationToken cancellationToken = default)
    {
        using var connection = Open();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var chunk = connection.CreateCommand();
            chunk.CommandText = "DELETE FROM entries WHERE id IN (SELECT id FROM entries WHERE root_id = $r LIMIT 5000);";
            chunk.Parameters.AddWithValue("$r", rootId);
            if (chunk.ExecuteNonQuery() == 0)
            {
                break;
            }
        }

        using var reset = connection.CreateCommand();
        reset.CommandText = "UPDATE roots SET last_scan_utc = NULL, last_scan_ms = NULL, state = 0, error = NULL WHERE id = $r;";
        reset.Parameters.AddWithValue("$r", rootId);
        reset.ExecuteNonQuery();
    }

    public void SetRootState(long rootId, IndexRootState state, string? error = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE roots SET state = $s, error = $e WHERE id = $r;";
        command.Parameters.AddWithValue("$s", (int)state);
        command.Parameters.AddWithValue("$e", (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("$r", rootId);
        command.ExecuteNonQuery();
    }

    public void CompleteScan(long rootId, TimeSpan duration)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE roots SET state = 2, error = NULL, last_scan_utc = $now, last_scan_ms = $ms WHERE id = $r;";
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        command.Parameters.AddWithValue("$ms", (long)duration.TotalMilliseconds);
        command.Parameters.AddWithValue("$r", rootId);
        command.ExecuteNonQuery();
    }

    /// <summary>Total size of index.db and its WAL file, for the settings page.</summary>
    public long FileSizeBytes()
    {
        long total = 0;
        foreach (var file in new[] { FilePath, FilePath + "-wal", FilePath + "-shm" })
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Exists)
                {
                    total += info.Length;
                }
            }
            catch (IOException)
            {
            }
        }

        return total;
    }

    // ----- Entries (writer side; used by the indexer with its own connection) ------------------

    internal static Dictionary<string, IndexEntryStamp> GetChildren(SqliteConnection connection, SqliteTransaction? transaction, string parent)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, name, is_dir, size, modified_utc, created_utc, attributes, content_state FROM entries WHERE parent = $p;";
        command.Parameters.AddWithValue("$p", parent);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, IndexEntryStamp>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            var stamp = new IndexEntryStamp(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2) != 0, reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5), (int)reader.GetInt64(6), (ContentState)reader.GetInt64(7));
            result[stamp.Name] = stamp;
        }

        return result;
    }

    /// <summary>Deletes a folder's row and everything below it.</summary>
    internal static void DeleteSubtree(SqliteConnection connection, SqliteTransaction? transaction, string folderPath)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var prefix = folderPath.TrimEnd('\\', '/');
        command.CommandText = "DELETE FROM entries WHERE path = $p OR (path >= $lo AND path < $hi);";
        command.Parameters.AddWithValue("$p", prefix);
        command.Parameters.AddWithValue("$lo", prefix + "\\");
        command.Parameters.AddWithValue("$hi", prefix + "]");
        command.ExecuteNonQuery();
    }

    internal static void DeleteEntry(SqliteConnection connection, SqliteTransaction? transaction, long id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM entries WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    // ----- Content ------------------------------------------------------------------------------

    internal static List<(long Id, string Path)> NextContentBatch(SqliteConnection connection, long rootId, int count)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, path FROM entries WHERE root_id = $r AND content_state = 1 LIMIT $n;";
        command.Parameters.AddWithValue("$r", rootId);
        command.Parameters.AddWithValue("$n", count);
        using var reader = command.ExecuteReader();
        var list = new List<(long, string)>();
        while (reader.Read())
        {
            list.Add((reader.GetInt64(0), reader.GetString(1)));
        }

        return list;
    }

    internal static void StoreContent(SqliteConnection connection, SqliteTransaction transaction, long id, ContentState state, string? text)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM entry_text WHERE rowid = $id;";
            delete.Parameters.AddWithValue("$id", id);
            delete.ExecuteNonQuery();
        }

        if (state == ContentState.Indexed && !string.IsNullOrWhiteSpace(text))
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO entry_text (rowid, body) VALUES ($id, $body);";
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$body", text);
            insert.ExecuteNonQuery();
        }

        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE entries SET content_state = $s WHERE id = $id;";
        update.Parameters.AddWithValue("$s", (int)state);
        update.Parameters.AddWithValue("$id", id);
        update.ExecuteNonQuery();
    }

    // ----- Queries --------------------------------------------------------------------------------

    /// <summary>
    /// Streams index rows that may match <paramref name="query"/> under <paramref name="scopes"/> (null: every
    /// root in <paramref name="rootIds"/>). The SQL narrows by the cheap filters; callers still run
    /// <see cref="SearchQuery.Matches"/> on each row for the exact rules.
    /// </summary>
    public IEnumerable<IndexHit> Query(SearchQuery query, IReadOnlyList<long> rootIds, IReadOnlyList<string>? scopes, bool includeHidden, CancellationToken cancellationToken)
    {
        if (rootIds.Count == 0)
        {
            yield break;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        var sql = new StringBuilder();
        var content = query.Content is { Length: > 0 };
        sql.Append("SELECT e.path, e.parent, e.name, e.is_dir, e.size, e.created_utc, e.modified_utc, e.attributes");
        sql.Append(content ? ", snippet(entry_text, 0, '', '', '…', 14) FROM entry_text JOIN entries e ON e.id = entry_text.rowid" : ", NULL FROM entries e");
        sql.Append(" WHERE e.root_id IN (");
        for (var i = 0; i < rootIds.Count; i++)
        {
            sql.Append(i == 0 ? "" : ",").Append("$r").Append(i);
            command.Parameters.AddWithValue("$r" + i, rootIds[i]);
        }

        sql.Append(')');

        if (scopes is { Count: > 0 })
        {
            sql.Append(" AND (");
            for (var i = 0; i < scopes.Count; i++)
            {
                var prefix = scopes[i].TrimEnd('\\', '/'); // "D:" for "D:\", so children are "D:\..."
                sql.Append(i == 0 ? "" : " OR ").Append($"(e.path >= $slo{i} AND e.path < $shi{i})");
                command.Parameters.AddWithValue("$slo" + i, prefix + "\\");
                command.Parameters.AddWithValue("$shi" + i, prefix + "]");
            }

            sql.Append(')');
        }

        if (content)
        {
            sql.Append(" AND entry_text MATCH $fts");
            command.Parameters.AddWithValue("$fts", ToFtsPhrase(query.Content!));
        }

        if (query.FoldersOnly == true)
        {
            sql.Append(" AND e.is_dir = 1");
        }
        else if (query.FilesOnly)
        {
            sql.Append(" AND e.is_dir = 0");
        }

        if (query.Extensions.Count > 0)
        {
            sql.Append(" AND e.ext IN (");
            var i = 0;
            foreach (var extension in query.Extensions)
            {
                sql.Append(i == 0 ? "" : ",").Append("$x").Append(i);
                command.Parameters.AddWithValue("$x" + i, extension);
                i++;
            }

            sql.Append(')');
        }

        AddRange(sql, command, "e.size", query.MinSize, query.MaxSize, inclusiveMax: true);
        AddRange(sql, command, "e.modified_utc", ToUtcTicks(query.ModifiedAfter), ToUtcTicks(query.ModifiedBefore), inclusiveMax: false);
        AddRange(sql, command, "e.created_utc", ToUtcTicks(query.CreatedAfter), ToUtcTicks(query.CreatedBefore), inclusiveMax: false);

        if (!includeHidden && !query.NeedsHiddenItems)
        {
            sql.Append(" AND (e.attributes & 6) = 0"); // Hidden | System
        }

        var termIndex = 0;
        foreach (var term in query.NameTerms)
        {
            if (term.IndexOfAny(['*', '?']) >= 0)
            {
                continue; // wildcards are checked by the regex afterwards
            }

            sql.Append($" AND e.name LIKE $n{termIndex} ESCAPE '^'");
            command.Parameters.AddWithValue("$n" + termIndex, "%" + EscapeLike(term) + "%");
            termIndex++;
        }

        if (content)
        {
            sql.Append(" ORDER BY bm25(entry_text)");
        }

        sql.Append(';');
        command.CommandText = sql.ToString();

        using var reader = command.ExecuteReader();
        var rows = 0;
        while (reader.Read())
        {
            if (++rows % 512 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            yield return new IndexHit(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3) != 0,
                reader.GetInt64(4),
                new DateTime(reader.GetInt64(5), DateTimeKind.Utc),
                new DateTime(reader.GetInt64(6), DateTimeKind.Utc),
                (FileAttributes)reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetString(8));
        }
    }

    /// <summary>Number of files still waiting for their text to be read, under the given roots.</summary>
    public long CountPendingContent(IReadOnlyList<long> rootIds)
    {
        if (rootIds.Count == 0)
        {
            return 0;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM entries WHERE content_state = 1 AND root_id IN ({string.Join(',', rootIds)});";
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    /// <summary>Quotes user text as one FTS5 phrase; the last word also matches as a prefix ("invoic" finds "invoice").</summary>
    internal static string ToFtsPhrase(string text) => "\"" + text.Replace("\"", "\"\"") + "\"*";

    private static string EscapeLike(string text) => text.Replace("^", "^^").Replace("%", "^%").Replace("_", "^_");

    private static long? ToUtcTicks(DateTime? local) =>
        local is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime().Ticks : null;

    private static void AddRange(StringBuilder sql, SqliteCommand command, string column, long? min, long? max, bool inclusiveMax)
    {
        var name = column.Replace("e.", "").Replace("_", "");
        if (min is { } lo)
        {
            sql.Append($" AND {column} >= $min{name}");
            command.Parameters.AddWithValue("$min" + name, lo);
        }

        if (max is { } hi)
        {
            sql.Append(inclusiveMax ? $" AND {column} <= $max{name}" : $" AND {column} < $max{name}");
            command.Parameters.AddWithValue("$max" + name, hi);
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
