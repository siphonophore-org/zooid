#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Stores the hints peers have sent this server that are not yet applied.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class InboundHintStore : QueueStoreBase
{
    // Read and set only inside a write, so it never misses a row another thread parks.
    private bool _mayHoldParked = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="InboundHintStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the database the hints are stored in.</param>
    /// <param name="logger">Writes database failures.</param>
    public InboundHintStore(ISyncDatabaseProvider databaseProvider, ILogger<InboundHintStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>
    /// Stores a received hint, refreshing a row for the same origin, kind, and key with the newer hint id and stamp.
    /// A hint that arrives while an older one waits is therefore never applied twice.
    /// </summary>
    /// <param name="row">The hint to store, which receives its row id.</param>
    public void Enqueue(InboundHint row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO InboundHints (
                    HintId, OriginServerId, Kind, Key, ItemPath, ItemId, ItemType, Name,
                    VersionServerId, VersionTimestamp, Recorded, ReceivedAt, Attempts, NextAttempt, LastError, ParkedPath
                ) VALUES (
                    @hint, @origin, @kind, @key, @itemPath, @itemId, @itemType, @name,
                    @versionServer, @versionAt, @recorded, @received, 0, @next, @error, @parked
                )
                ON CONFLICT(OriginServerId, Kind, Key) DO UPDATE SET
                    HintId = @hint,
                    Recorded = MAX(Recorded, @recorded),
                    ItemPath = CASE WHEN @versionAt >= VersionTimestamp THEN @itemPath ELSE ItemPath END,
                    ItemId = CASE WHEN @versionAt >= VersionTimestamp THEN @itemId ELSE ItemId END,
                    ItemType = CASE WHEN @versionAt >= VersionTimestamp THEN @itemType ELSE ItemType END,
                    Name = CASE WHEN @versionAt >= VersionTimestamp THEN @name ELSE Name END,
                    VersionServerId = CASE WHEN @versionAt >= VersionTimestamp THEN @versionServer ELSE VersionServerId END,
                    VersionTimestamp = CASE WHEN @versionAt >= VersionTimestamp THEN @versionAt ELSE VersionTimestamp END,
                    ReceivedAt = @received,
                    Attempts = 0,
                    NextAttempt = CASE WHEN @versionAt >= VersionTimestamp THEN @next ELSE NextAttempt END,
                    LastError = CASE WHEN @versionAt >= VersionTimestamp THEN @error ELSE LastError END,
                    ParkedPath = CASE WHEN @versionAt >= VersionTimestamp THEN @parked ELSE ParkedPath END
                RETURNING Id";
            SqlValues.Add(cmd, "@hint", row.HintId);
            SqlValues.Add(cmd, "@origin", OriginKey(row.OriginServerId));
            SqlValues.Add(cmd, "@kind", (int)row.Kind);
            SqlValues.Add(cmd, "@key", row.Key);
            SqlValues.Add(cmd, "@itemPath", row.ItemPath);
            SqlValues.Add(cmd, "@itemId", row.ItemId);
            SqlValues.Add(cmd, "@itemType", row.ItemType);
            SqlValues.Add(cmd, "@name", row.Name);
            SqlValues.Add(cmd, "@versionServer", row.VersionServerId);
            SqlValues.Add(cmd, "@versionAt", SqlValues.FormatTime(row.VersionTimestamp));
            SqlValues.Add(cmd, "@recorded", row.Recorded ? 1 : 0);
            SqlValues.Add(cmd, "@received", SqlValues.FormatTime(row.ReceivedAt));
            SqlValues.Add(cmd, "@next", SqlValues.FormatTime(row.NextAttempt < row.ReceivedAt ? row.ReceivedAt : row.NextAttempt));
            SqlValues.Add(cmd, "@parked", row.ParkedPath);
            SqlValues.Add(cmd, "@error", row.ParkedPath is null ? null : row.LastError);
            row.Id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            _mayHoldParked |= row.ParkedPath is not null;
        });
    }

    /// <summary>Returns the due rows of one lane, which is content, whose applies download files, or everything else.</summary>
    /// <param name="utcNow">Rows due at or before this time are returned.</param>
    /// <param name="limit">The most rows to return.</param>
    /// <param name="content"><c>true</c> for content rows, <c>false</c> for the rest.</param>
    /// <returns>The rows.</returns>
    public IList<InboundHint> GetDue(DateTime utcNow, int limit, bool content) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = content
            ? "SELECT * FROM InboundHints WHERE NextAttempt <= @now AND Kind = @kind ORDER BY Id LIMIT @limit"
            : "SELECT * FROM InboundHints WHERE NextAttempt <= @now AND Kind <> @kind ORDER BY Id LIMIT @limit";
        SqlValues.Add(cmd, "@now", SqlValues.FormatTime(utcNow));
        SqlValues.Add(cmd, "@kind", (int)HintKind.Content);
        SqlValues.Add(cmd, "@limit", limit);
        return ReadAll(cmd);
    });

    /// <summary>Returns the newest rows, for the dashboard's list, which shows the latest first.</summary>
    /// <param name="limit">The most rows to return.</param>
    /// <returns>The rows.</returns>
    public IList<InboundHint> GetRecent(int limit) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM InboundHints ORDER BY Id DESC LIMIT @limit";
        SqlValues.Add(cmd, "@limit", limit);
        return ReadAll(cmd);
    });

    /// <summary>Returns one row.</summary>
    /// <param name="id">The id of the row to read.</param>
    /// <returns>The row, or null when it is gone.</returns>
    public InboundHint? Get(long id) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM InboundHints WHERE Id = @id";
        SqlValues.Add(cmd, "@id", id);
        return ReadAll(cmd).FirstOrDefault();
    });

    /// <summary>Returns every row whose apply has failed at least once and is waiting to be tried again.</summary>
    /// <returns>The rows, oldest first.</returns>
    public IList<InboundHint> GetFailing() => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM InboundHints WHERE Attempts > 0 ORDER BY Id";
        return ReadAll(cmd);
    });

    /// <summary>Counts the rows whose apply has failed at least once, for the dashboard.</summary>
    /// <returns>How many rows.</returns>
    public int CountFailing() => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM InboundHints WHERE Attempts > 0";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    });

    /// <summary>
    /// Makes every row whose apply has failed due with its attempts cleared, so each is tried again with its full allowance.
    /// </summary>
    /// <param name="utcNow">The time the rows become due.</param>
    /// <returns>How many rows were made due.</returns>
    public int RetryFailing(DateTime utcNow) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE InboundHints SET Attempts = 0, NextAttempt = @now WHERE Attempts > 0";
        SqlValues.Add(cmd, "@now", SqlValues.FormatTime(utcNow));
        return cmd.ExecuteNonQuery();
    });

    /// <summary>Returns every row from one origin, for the status that origin reads.</summary>
    /// <param name="originServerId">The origin's server id.</param>
    /// <returns>The rows.</returns>
    public IList<InboundHint> GetForOrigin(string originServerId) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM InboundHints WHERE OriginServerId = @origin ORDER BY Id";
        SqlValues.Add(cmd, "@origin", OriginKey(originServerId));
        return ReadAll(cmd);
    });

    /// <summary>Counts the rows held from one origin, parked rows aside, so a full queue can answer busy and not grow.</summary>
    /// <param name="originServerId">The origin's server id.</param>
    /// <returns>How many rows.</returns>
    public int CountForOrigin(string originServerId) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM InboundHints WHERE OriginServerId = @origin AND ParkedPath IS NULL";
        SqlValues.Add(cmd, "@origin", OriginKey(originServerId));
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    });

    /// <summary>Removes the oldest parked rows from one origin beyond the number kept.</summary>
    /// <param name="originServerId">The origin's server id.</param>
    /// <param name="keep">How many of the newest parked rows to keep.</param>
    /// <returns>How many rows were removed.</returns>
    public int TrimParked(string originServerId, int keep) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM InboundHints WHERE Id IN (
                SELECT Id FROM InboundHints WHERE OriginServerId = @origin AND ParkedPath IS NOT NULL
                ORDER BY ReceivedAt DESC LIMIT -1 OFFSET @keep)";
        SqlValues.Add(cmd, "@origin", OriginKey(originServerId));
        SqlValues.Add(cmd, "@keep", keep);
        return cmd.ExecuteNonQuery();
    });

    /// <summary>Removes every row from one origin, for when its connection is cut.</summary>
    /// <param name="originServerId">The origin's server id.</param>
    /// <returns>How many rows were removed.</returns>
    public int DeleteForOrigin(string originServerId) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM InboundHints WHERE OriginServerId = @origin";
        SqlValues.Add(cmd, "@origin", OriginKey(originServerId));
        return cmd.ExecuteNonQuery();
    });

    /// <summary>
    /// Gives the form a server id is stored and looked up in.
    /// Server entries match ids in any case, so one peer is one origin however it spells its id.
    /// </summary>
    /// <param name="originServerId">The id as received.</param>
    /// <returns>The id, trimmed and in lower case.</returns>
    public static string OriginKey(string? originServerId) => (originServerId ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>Returns the oldest rows, the next to apply, up to the limit.</summary>
    /// <param name="limit">The most rows to return.</param>
    /// <returns>The rows, oldest first.</returns>
    public IList<InboundHint> GetOldest(int limit) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM InboundHints ORDER BY Id LIMIT @limit";
        SqlValues.Add(cmd, "@limit", limit);
        return ReadAll(cmd);
    });

    /// <summary>
    /// Removes a row once its work is done, but only while it still carries the stamp the apply worked from.
    /// The origin reuses one hint id for each object, so only the stamp tells a refreshed row, which stays and is applied again.
    /// </summary>
    /// <param name="id">The id of the row to remove.</param>
    /// <param name="appliedVersion">The time of the stamp the apply worked from.</param>
    /// <returns><c>true</c> when the row was removed.</returns>
    public bool Remove(long id, DateTime appliedVersion) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM InboundHints WHERE Id = @id AND VersionTimestamp <= @version";
        SqlValues.Add(cmd, "@id", id);
        SqlValues.Add(cmd, "@version", SqlValues.FormatTime(appliedVersion));
        return cmd.ExecuteNonQuery() > 0;
    });

    /// <summary>Removes a row by id regardless of its hint, for the operator.</summary>
    /// <param name="id">The id of the row to remove.</param>
    /// <returns><c>true</c> when a row was removed.</returns>
    public bool Delete(long id) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM InboundHints WHERE Id = @id";
        SqlValues.Add(cmd, "@id", id);
        return cmd.ExecuteNonQuery() > 0;
    });

    /// <summary>Schedules a row for another attempt after a failed apply, while it still carries the stamp that was tried.</summary>
    /// <param name="row">The row as tried.</param>
    /// <param name="nextAttempt">When to try again.</param>
    /// <param name="error">What went wrong.</param>
    public void Defer(InboundHint row, DateTime nextAttempt, string error)
    {
        ArgumentNullException.ThrowIfNull(row);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE InboundHints SET Attempts = Attempts + 1, NextAttempt = @next, LastError = @error WHERE Id = @id AND VersionTimestamp = @version";
            SqlValues.Add(cmd, "@next", SqlValues.FormatTime(nextAttempt));
            SqlValues.Add(cmd, "@error", error);
            SqlValues.Add(cmd, "@id", row.Id);
            SqlValues.Add(cmd, "@version", SqlValues.FormatTime(row.VersionTimestamp));
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Puts a row off without counting an attempt, for a row that could not start because the scheduled task was running.
    /// </summary>
    /// <param name="row">The row as tried.</param>
    /// <param name="nextAttempt">When to try again.</param>
    /// <param name="reason">Why the row could not start.</param>
    public void Postpone(InboundHint row, DateTime nextAttempt, string reason)
    {
        ArgumentNullException.ThrowIfNull(row);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE InboundHints SET NextAttempt = @next, LastError = @reason WHERE Id = @id AND VersionTimestamp = @version";
            SqlValues.Add(cmd, "@next", SqlValues.FormatTime(nextAttempt));
            SqlValues.Add(cmd, "@reason", reason);
            SqlValues.Add(cmd, "@id", row.Id);
            SqlValues.Add(cmd, "@version", SqlValues.FormatTime(row.VersionTimestamp));
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Sets a row aside until the local object it waits for appears or the time runs out, without counting an attempt.
    /// </summary>
    /// <param name="row">The row as tried.</param>
    /// <param name="parkKey">The key the row waits under.</param>
    /// <param name="until">When to try the row again regardless.</param>
    /// <param name="reason">What the row is waiting for.</param>
    public void Park(InboundHint row, string parkKey, DateTime until, string reason)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentException.ThrowIfNullOrWhiteSpace(parkKey);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE InboundHints SET ParkedPath = @parked, NextAttempt = @next, LastError = @reason WHERE Id = @id AND VersionTimestamp = @version";
            SqlValues.Add(cmd, "@parked", parkKey);
            SqlValues.Add(cmd, "@next", SqlValues.FormatTime(until));
            SqlValues.Add(cmd, "@reason", reason);
            SqlValues.Add(cmd, "@id", row.Id);
            SqlValues.Add(cmd, "@version", SqlValues.FormatTime(row.VersionTimestamp));
            cmd.ExecuteNonQuery();
            _mayHoldParked = true;
        });
    }

    /// <summary>
    /// Makes parked rows due when they would otherwise wait past the park window.
    /// They are applied once more, then parked again with the current window or dropped when it has passed.
    /// </summary>
    /// <param name="utcNow">The time the rows become due.</param>
    /// <param name="window">The current park window.</param>
    /// <returns>How many rows were made due.</returns>
    public int ShortenParked(DateTime utcNow, TimeSpan window) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE InboundHints SET NextAttempt = @now WHERE ParkedPath IS NOT NULL AND NextAttempt > @latest";
        SqlValues.Add(cmd, "@now", SqlValues.FormatTime(utcNow));
        SqlValues.Add(cmd, "@latest", SqlValues.FormatTime(utcNow + window));
        return cmd.ExecuteNonQuery();
    });

    /// <summary>
    /// Makes the rows parked under a key due, since what they waited for appeared.
    /// It reads nothing once no row is parked, so a scan that adds thousands of items costs no write each.
    /// </summary>
    /// <param name="parkKey">The key the rows wait under.</param>
    /// <param name="utcNow">The time the rows become due.</param>
    /// <returns>How many rows were made due.</returns>
    public int WakeParked(string parkKey, DateTime utcNow) => Write(conn =>
    {
        if (!_mayHoldParked)
        {
            return 0;
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE InboundHints SET ParkedPath = NULL, NextAttempt = @now, LastError = NULL WHERE ParkedPath = @parked COLLATE NOCASE";
        SqlValues.Add(cmd, "@parked", parkKey);
        SqlValues.Add(cmd, "@now", SqlValues.FormatTime(utcNow));
        var woken = cmd.ExecuteNonQuery();
        using var left = conn.CreateCommand();
        left.CommandText = "SELECT EXISTS(SELECT 1 FROM InboundHints WHERE ParkedPath IS NOT NULL)";
        _mayHoldParked = Convert.ToInt64(left.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
        return woken;
    });

    /// <summary>Counts the rows.</summary>
    /// <returns>The count.</returns>
    public int Count() => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM InboundHints";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    });

    /// <summary>Runs a query and maps every row it returns.</summary>
    private static List<InboundHint> ReadAll(SqliteCommand cmd)
    {
        using var reader = cmd.ExecuteReader();
        var rows = new List<InboundHint>();
        while (reader.Read())
        {
            rows.Add(Map(reader));
        }

        return rows;
    }

    /// <summary>Maps one database row to a hint.</summary>
    private static InboundHint Map(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(reader.GetOrdinal("Id")),
        HintId = reader.GetString(reader.GetOrdinal("HintId")),
        OriginServerId = reader.GetString(reader.GetOrdinal("OriginServerId")),
        Kind = (HintKind)reader.GetInt32(reader.GetOrdinal("Kind")),
        Key = reader.GetString(reader.GetOrdinal("Key")),
        ItemPath = SqlValues.ReadText(reader, "ItemPath"),
        ItemType = SqlValues.ReadText(reader, "ItemType"),
        ItemId = SqlValues.ReadText(reader, "ItemId"),
        Name = SqlValues.ReadText(reader, "Name"),
        VersionServerId = reader.GetString(reader.GetOrdinal("VersionServerId")),
        VersionTimestamp = SqlValues.ParseTime(reader.GetString(reader.GetOrdinal("VersionTimestamp"))),
        Recorded = reader.GetInt32(reader.GetOrdinal("Recorded")) != 0,
        ReceivedAt = SqlValues.ParseTime(reader.GetString(reader.GetOrdinal("ReceivedAt"))),
        Attempts = reader.GetInt32(reader.GetOrdinal("Attempts")),
        NextAttempt = SqlValues.ParseTime(reader.GetString(reader.GetOrdinal("NextAttempt"))),
        LastError = SqlValues.ReadText(reader, "LastError"),
        ParkedPath = SqlValues.ReadText(reader, "ParkedPath")
    };
}
