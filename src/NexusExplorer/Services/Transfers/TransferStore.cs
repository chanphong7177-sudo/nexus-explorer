using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NexusExplorer.Services.Data;

namespace NexusExplorer.Services.Transfers;

/// <summary>
/// Keeps the Transfer Center's queue and recent transfers in the local database, so a transfer cut off
/// by a crash or shutdown shows up again (as Interrupted) and its partial file is cleaned up.
/// </summary>
public interface ITransferStore
{
    /// <summary>Saves a new job and gives it its id.</summary>
    void Add(TransferJob job);

    /// <summary>Saves the job's state and counters. Never throws (a failure is logged).</summary>
    void Save(TransferJob job);

    /// <summary>
    /// Takes over an interrupted transfer to run it again. False when another NEXUS Explorer window
    /// already took it.
    /// </summary>
    bool TryClaim(TransferJob job);

    void Remove(long id);

    /// <summary>Removes finished transfers (not queued, running or interrupted ones).</summary>
    void RemoveFinished();

    /// <summary>
    /// Loads the most recent transfers. Ones that were still queued or running when their window closed
    /// are marked Interrupted, and their partial files are deleted. Transfers another open NEXUS Explorer
    /// window is running are left to that window and not returned.
    /// </summary>
    Task<IReadOnlyList<TransferJob>> RecoverAsync(int limit, CancellationToken cancellationToken = default);
}

public sealed class TransferStore(INexusDatabase database, IAppLogger log) : ITransferStore
{
    /// <summary>Finished transfers kept for the list; older ones are dropped.</summary>
    public const int MaxKept = 200;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>This process, as "pid:start ticks" (a pid alone can be reused).</summary>
    internal static readonly string CurrentOwner = OwnerOf(System.Diagnostics.Process.GetCurrentProcess());

    public bool TryClaim(TransferJob job)
    {
        var claimed = false;
        Run(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE transfers SET owner = $owner, state = {(int)TransferState.Queued} WHERE id = $id AND (owner = $owner OR state IN ({(int)TransferState.Interrupted}, {(int)TransferState.Failed}, {(int)TransferState.CompletedWithErrors}, {(int)TransferState.Cancelled}));";
            command.Parameters.AddWithValue("$owner", CurrentOwner);
            command.Parameters.AddWithValue("$id", job.Id);
            claimed = command.ExecuteNonQuery() > 0;
        });
        return claimed || job.Id <= 0;
    }

    private static string OwnerOf(System.Diagnostics.Process process)
    {
        try
        {
            return $"{process.Id}:{process.StartTime.ToUniversalTime().Ticks}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return $"{process.Id}:0";
        }
    }

    /// <summary>True when the window that owns a transfer is still open.</summary>
    private static bool IsAlive(string owner)
    {
        if (owner.Length == 0 || owner == CurrentOwner)
        {
            return false;
        }

        var pid = owner.Split(':')[0];
        if (!int.TryParse(pid, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return false;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return OwnerOf(process) == owner;
        }
        catch (ArgumentException)
        {
            return false; // no such process
        }
    }

    public void Add(TransferJob job)
    {
        Run(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO transfers (kind, sources, destination, verify, state, created_utc, owner)
                VALUES ($kind, $sources, $destination, $verify, $state, $created, $owner);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$kind", (int)job.Kind);
            command.Parameters.AddWithValue("$sources", JsonSerializer.Serialize(job.Sources, Json));
            command.Parameters.AddWithValue("$destination", job.Destination);
            command.Parameters.AddWithValue("$verify", job.Options.Verify ? 1 : 0);
            command.Parameters.AddWithValue("$state", (int)job.State);
            command.Parameters.AddWithValue("$created", Text(job.Created));
            command.Parameters.AddWithValue("$owner", CurrentOwner);
            job.Id = (long)(command.ExecuteScalar() ?? 0L);
        });
    }

    public void Save(TransferJob job)
    {
        if (job.Id <= 0)
        {
            return;
        }

        var errors = job.Errors.Select(e => new StoredError(e.Path, e.Message, e.CanRetryWithWindows)).ToList();
        Run(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE transfers SET state = $state, started_utc = $started, finished_utc = $finished,
                    files_total = $filesTotal, files_done = $filesDone, files_skipped = $filesSkipped,
                    bytes_total = $bytesTotal, bytes_done = $bytesDone, temp_path = $temp, message = $message, errors = $errors
                WHERE id = $id;
                """;
            command.Parameters.AddWithValue("$id", job.Id);
            command.Parameters.AddWithValue("$state", (int)job.State);
            command.Parameters.AddWithValue("$started", (object?)Text(job.Started) ?? DBNull.Value);
            command.Parameters.AddWithValue("$finished", (object?)Text(job.Finished) ?? DBNull.Value);
            command.Parameters.AddWithValue("$filesTotal", job.FilesTotal);
            command.Parameters.AddWithValue("$filesDone", job.FilesDone);
            command.Parameters.AddWithValue("$filesSkipped", job.FilesSkipped);
            command.Parameters.AddWithValue("$bytesTotal", job.BytesTotal);
            command.Parameters.AddWithValue("$bytesDone", job.BytesDone);
            command.Parameters.AddWithValue("$temp", (object?)job.TempPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$message", (object?)job.Message ?? DBNull.Value);
            command.Parameters.AddWithValue("$errors", JsonSerializer.Serialize(errors, Json));
            command.ExecuteNonQuery();
        });
    }

    public void Remove(long id) => Run(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM transfers WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    });

    public void RemoveFinished() => Run(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM transfers WHERE state IN ({(int)TransferState.Completed}, {(int)TransferState.CompletedWithErrors}, {(int)TransferState.Failed}, {(int)TransferState.Cancelled});";
        command.ExecuteNonQuery();
    });

    public async Task<IReadOnlyList<TransferJob>> RecoverAsync(int limit, CancellationToken cancellationToken = default)
    {
        await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<TransferJob>>(() =>
        {
            var jobs = new List<TransferJob>();
            try
            {
                using var connection = database.Open();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = """
                        SELECT id, kind, sources, destination, verify, state, created_utc, started_utc, finished_utc,
                               files_total, files_done, files_skipped, bytes_total, bytes_done, temp_path, message, errors, owner
                        FROM transfers ORDER BY id DESC LIMIT $limit;
                        """;
                    command.Parameters.AddWithValue("$limit", limit);
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        // Another open window is still running this one: it is that window's to show.
                        var runningElsewhere = !((TransferState)reader.GetInt32(5)).IsFinished() && IsAlive(reader.GetString(17));
                        if (!runningElsewhere && Read(reader) is { } job)
                        {
                            jobs.Add(job);
                        }
                    }
                }

                foreach (var job in jobs.Where(j => !j.State.IsFinished() && j.State != TransferState.Interrupted))
                {
                    // The app stopped while this was queued or running. Nothing is half-written under a real
                    // name (copies are renamed only when complete); remove the partial file and offer a retry.
                    if (job.TempPath is { } temp)
                    {
                        TransferEngine.TryDelete(temp);
                        job.TempPath = null;
                    }

                    var wasQueued = job.State == TransferState.Queued;
                    job.State = TransferState.Interrupted;
                    job.Message = wasQueued
                        ? "NEXUS Explorer closed before this transfer started."
                        : "NEXUS Explorer closed before this transfer finished. Retry to finish it; files already done are recognised.";
                    Save(job);
                }

                using (var trim = connection.CreateCommand())
                {
                    trim.CommandText = $"DELETE FROM transfers WHERE id NOT IN (SELECT id FROM transfers ORDER BY id DESC LIMIT {MaxKept});";
                    trim.ExecuteNonQuery();
                }
            }
            catch (SqliteException ex)
            {
                log.Error("Transfer list could not be loaded.", ex);
            }

            return jobs;
        }, cancellationToken).ConfigureAwait(false);
    }

    private TransferJob? Read(SqliteDataReader r)
    {
        try
        {
            var sources = JsonSerializer.Deserialize<List<string>>(r.GetString(2), Json) ?? [];
            var job = new TransferJob(r.GetInt64(0), (TransferKind)r.GetInt32(1), sources, r.GetString(3), new TransferOptions(r.GetInt32(4) != 0), Parse(r.GetString(6)) ?? DateTimeOffset.Now)
            {
                Started = r.IsDBNull(7) ? null : Parse(r.GetString(7)),
                Finished = r.IsDBNull(8) ? null : Parse(r.GetString(8)),
                FilesTotal = r.GetInt32(9),
                FilesDone = r.GetInt32(10),
                FilesSkipped = r.GetInt32(11),
                BytesTotal = r.GetInt64(12),
                BytesDone = r.GetInt64(13),
                TempPath = r.IsDBNull(14) ? null : r.GetString(14),
                Message = r.IsDBNull(15) ? null : r.GetString(15),
            };
            job.State = (TransferState)r.GetInt32(5);
            foreach (var error in JsonSerializer.Deserialize<List<StoredError>>(r.GetString(16), Json) ?? [])
            {
                job.AddError(new TransferError(error.Path, error.Message, error.CanRetryWithWindows));
            }

            return job;
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or FormatException)
        {
            log.Warn($"Transfer record {r.GetInt64(0)} could not be read: {ex.Message}");
            return null;
        }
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
            log.Error("Transfer list could not be saved.", ex);
        }
    }

    private static string? Text(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Parse(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value.ToLocalTime() : null;

    private sealed record StoredError(string Path, string Message, bool CanRetryWithWindows);
}
