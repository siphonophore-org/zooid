#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Records the media files that left this server's library and when, for <see cref="Kept"/>.
/// Jellyfin keeps no record of removals, so without this a server reading this one would have to list everything.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class RemovedItemsStore : QueueStoreBase
{
    /// <summary>How long a removal is remembered. A removal from further back waits for a full scan to find it.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

    /// <summary>
    /// Initializes a new instance of the <see cref="RemovedItemsStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes log entries.</param>
    public RemovedItemsStore(ISyncDatabaseProvider databaseProvider, ILogger<RemovedItemsStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>Records that an item left the library, with the path it had, so a caller hears only of items in libraries offered to it.</summary>
    /// <param name="itemId">The item's id here, without dashes.</param>
    /// <param name="path">The item's path, or null when it had none.</param>
    /// <param name="when">When it left.</param>
    /// <exception cref="ArgumentException">The id is empty.</exception>
    public void Note(string itemId, string? path, DateTime when)
    {
        ArgumentException.ThrowIfNullOrEmpty(itemId);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO RemovedItems (ItemId, RemovedAt, Path) VALUES (@id, @at, @path)";
            SqlValues.Add(cmd, "@id", itemId);
            SqlValues.Add(cmd, "@at", SqlValues.FormatTime(when));
            SqlValues.Add(cmd, "@path", path);
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Records that a copy from another server was removed, with its origin.
    /// A removal with no path or no origin cannot be reported, so it records nothing.
    /// </summary>
    /// <param name="path">Where the copy sat.</param>
    /// <param name="originServerId">The copy's origin.</param>
    /// <param name="when">When it was removed.</param>
    public void NoteCopy(string? path, string? originServerId, DateTime when)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(originServerId))
        {
            return;
        }

        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO RemovedItems (ItemId, RemovedAt, Path, OriginServerId) VALUES ('', @at, @path, @origin)";
            SqlValues.Add(cmd, "@at", SqlValues.FormatTime(when));
            SqlValues.Add(cmd, "@path", path);
            SqlValues.Add(cmd, "@origin", originServerId);
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Reads the ids removed since a time.
    /// </summary>
    /// <param name="since">Removals at or after this are returned.</param>
    /// <param name="inside">Whether a removed item's path may be named, or null to name every one.</param>
    /// <returns>The ids, each once.</returns>
    public IReadOnlyList<string> Since(DateTime since, Func<string?, bool>? inside = null) => Read(conn =>
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ItemId, Path FROM RemovedItems WHERE RemovedAt >= @since AND ItemId <> ''";
        SqlValues.Add(cmd, "@since", SqlValues.FormatTime(since));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (inside is null || inside(reader.IsDBNull(1) ? null : reader.GetString(1)))
            {
                ids.Add(reader.GetString(0));
            }
        }

        return (IReadOnlyList<string>)ids.ToList();
    });

    /// <summary>
    /// Reads the copies removed since a time that another server gave this one, each with its origin.
    /// Jellyfin lists a removed file until its next library scan, so a peer still learns whose file it was.
    /// </summary>
    /// <param name="since">Removals at or after this are returned.</param>
    /// <returns>Path and origin pairs.</returns>
    public IReadOnlyList<KeyValuePair<string, string>> CopiesSince(DateTime since) => Read(conn =>
    {
        var copies = new List<KeyValuePair<string, string>>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Path, OriginServerId FROM RemovedItems WHERE RemovedAt >= @since AND Path IS NOT NULL AND OriginServerId IS NOT NULL AND OriginServerId <> ''";
        SqlValues.Add(cmd, "@since", SqlValues.FormatTime(since));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            copies.Add(new KeyValuePair<string, string>(reader.GetString(0), reader.GetString(1)));
        }

        return (IReadOnlyList<KeyValuePair<string, string>>)copies;
    });

    /// <summary>Forgets removals older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <returns>How many were forgotten.</returns>
    public int Trim(DateTime before) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM RemovedItems WHERE RemovedAt < @before";
        SqlValues.Add(cmd, "@before", SqlValues.FormatTime(before));
        return cmd.ExecuteNonQuery();
    });
}
