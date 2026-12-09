using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace NexusExplorer.Services.History;

public enum OperationKind
{
    Copy = 0,
    Move = 1,
    Rename = 2,
    BatchRename = 3,
    /// <summary>Sent to the Recycle Bin.</summary>
    Recycle = 4,
    DeletePermanently = 5,
    NewFolder = 6,
    NewFile = 7,
}

public enum OperationState
{
    Done = 0,
    Undone = 1,
    /// <summary>Undo did what was safe; some items were left (see the message).</summary>
    PartlyUndone = 2,
    NotUndoable = 3,
}

/// <summary>
/// One item of an operation. <see cref="Source"/> is where it was before, <see cref="Destination"/> where
/// it is after (empty for deletes). Size and date are the destination's when recorded, so undo can tell
/// whether a copy was changed since.
/// </summary>
public sealed record OperationItem(string Source, string Destination, bool IsFolder = false, long Size = 0, DateTime ModifiedUtc = default, bool ReplacedInRecycleBin = false);

public sealed class OperationRecord
{
    public long Id { get; set; }
    public OperationKind Kind { get; init; }
    public required string Title { get; init; }
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Created { get; init; }
    public required IReadOnlyList<OperationItem> Items { get; init; }
    public OperationState State { get; set; }
    public string? Message { get; set; }

    public bool CanUndo => State == OperationState.Done && Kind != OperationKind.DeletePermanently && Items.Count > 0;
}

/// <summary>Every file operation NEXUS performed, kept in the local database (newest first).</summary>
public interface IOperationHistory
{
    /// <summary>Raised (on any thread) when a record is added or changes.</summary>
    event EventHandler? Changed;

    /// <summary>Saves a record. Never throws (a failure is logged).</summary>
    void Record(OperationRecord record);

    void Update(OperationRecord record);

    Task<IReadOnlyList<OperationRecord>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

public sealed class OperationHistory(INexusDatabase database, IAppLogger log) : IOperationHistory
{
    /// <summary>Records kept; older ones are dropped.</summary>
    public const int MaxKept = 500;

    /// <summary>Items kept per record (a huge copy keeps the first ones; undo says so).</summary>
    public const int MaxItems = 20000;

    private static readonly JsonSerializerOptions Json = new();

    public event EventHandler? Changed;

    public void Record(OperationRecord record)
    {
        if (record.Kind == OperationKind.DeletePermanently)
        {
            record.State = OperationState.NotUndoable;
            record.Message ??= "Permanently deleted items can’t be brought back.";
        }

        Run(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO operations (kind, title, started_utc, created_utc, items, state, message)
                VALUES ($kind, $title, $started, $created, $items, $state, $message);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$kind", (int)record.Kind);
            command.Parameters.AddWithValue("$title", record.Title);
            command.Parameters.AddWithValue("$started", Text(record.Started));
            command.Parameters.AddWithValue("$created", Text(record.Created));
            command.Parameters.AddWithValue("$items", JsonSerializer.Serialize(record.Items.Take(MaxItems), Json));
            command.Parameters.AddWithValue("$state", (int)record.State);
            command.Parameters.AddWithValue("$message", (object?)record.Message ?? DBNull.Value);
            record.Id = (long)(command.ExecuteScalar() ?? 0L);

            using var trim = connection.CreateCommand();
            trim.CommandText = $"DELETE FROM operations WHERE id NOT IN (SELECT id FROM operations ORDER BY id DESC LIMIT {MaxKept});";
            trim.ExecuteNonQuery();
        });
        log.Info($"History: {record.Kind} “{record.Title}” ({record.Items.Count} item(s)).");
        RaiseChanged();
    }

    public void Update(OperationRecord record)
    {
        Run(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE operations SET state = $state, message = $message WHERE id = $id;";
            command.Parameters.AddWithValue("$id", record.Id);
            command.Parameters.AddWithValue("$state", (int)record.State);
            command.Parameters.AddWithValue("$message", (object?)record.Message ?? DBNull.Value);
            command.ExecuteNonQuery();
        });
        RaiseChanged();
    }

    public async Task<IReadOnlyList<OperationRecord>> GetRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<OperationRecord>>(() =>
        {
            var list = new List<OperationRecord>();
            try
            {
                using var connection = database.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT id, kind, title, started_utc, created_utc, items, state, message FROM operations ORDER BY id DESC LIMIT $limit;";
                command.Parameters.AddWithValue("$limit", limit);
                using var r = command.ExecuteReader();
                while (r.Read())
                {
                    try
                    {
                        list.Add(new OperationRecord
                        {
                            Id = r.GetInt64(0),
                            Kind = (OperationKind)r.GetInt32(1),
                            Title = r.GetString(2),
                            Started = Parse(r.GetString(3)),
                            Created = Parse(r.GetString(4)),
                            Items = JsonSerializer.Deserialize<List<OperationItem>>(r.GetString(5), Json) ?? [],
                            State = (OperationState)r.GetInt32(6),
                            Message = r.IsDBNull(7) ? null : r.GetString(7),
                        });
                    }
                    catch (JsonException ex)
                    {
                        log.Warn($"History record {r.GetInt64(0)} could not be read.", ex);
                    }
                }
            }
            catch (SqliteException ex)
            {
                log.Error("History could not be loaded.", ex);
            }

            return list;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await Task.Run(() => Run(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM operations;";
            command.ExecuteNonQuery();
        }), cancellationToken).ConfigureAwait(false);
        RaiseChanged();
    }

    private void Run(Action<SqliteConnection> action)
    {
        try
        {
            database.InitializeAsync().GetAwaiter().GetResult();
            using var connection = database.Open();
            action(connection);
        }
        catch (SqliteException ex)
        {
            log.Error("History could not be saved.", ex);
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            log.Warn("A history listener failed.", ex);
        }
    }

    private static string Text(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value.ToLocalTime() : DateTimeOffset.MinValue;
}
