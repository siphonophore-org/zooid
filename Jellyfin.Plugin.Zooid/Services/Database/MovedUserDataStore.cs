#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Holds watch state for files whose title folder moved, until Jellyfin lists each file at its new path and the state is put back.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class MovedUserDataStore : QueueStoreBase
{
    private const int Unknown = -1;
    private const int None = 0;
    private const int Some = 1;

    /// <summary>Whether any state waits, unknown until the table is first read, so a scan's added items mostly never reach the database.</summary>
    private int _waiting = Unknown;

    /// <summary>
    /// Initializes a new instance of the <see cref="MovedUserDataStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes log entries.</param>
    public MovedUserDataStore(ISyncDatabaseProvider databaseProvider, ILogger<MovedUserDataStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>
    /// Keeps one user's state for a moved file.
    /// </summary>
    /// <param name="data">The state.</param>
    public void Add(MovedUserData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO MovedUserData (LocalPath, UserId, Played, PositionTicks, PlayCount, LastPlayed, Favorite)
                VALUES (@p, @u, @pl, @pos, @c, @last, @fav)";
            SqlValues.Add(cmd, "@p", data.LocalPath);
            SqlValues.Add(cmd, "@u", data.UserId.ToString("N", CultureInfo.InvariantCulture));
            SqlValues.Add(cmd, "@pl", data.Played ? 1 : 0);
            SqlValues.Add(cmd, "@pos", data.PositionTicks);
            SqlValues.Add(cmd, "@c", data.PlayCount);
            SqlValues.Add(cmd, "@last", data.LastPlayed is { } last ? SqlValues.FormatTime(last) : null);
            SqlValues.Add(cmd, "@fav", data.Favorite ? 1 : 0);
            cmd.ExecuteNonQuery();
            Volatile.Write(ref _waiting, Some);
        });
    }

    /// <summary>
    /// Takes the states waiting for a file, removing them. With nothing waiting it returns at once, without the write lock.
    /// </summary>
    /// <param name="localPath">The file's path.</param>
    /// <returns>The states, one per user.</returns>
    public IReadOnlyList<MovedUserData> Take(string localPath)
    {
        ArgumentNullException.ThrowIfNull(localPath);
        if (Volatile.Read(ref _waiting) == None)
        {
            return Array.Empty<MovedUserData>();
        }

        return Write(conn =>
        {
            var found = new List<MovedUserData>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT UserId, Played, PositionTicks, PlayCount, LastPlayed, Favorite FROM MovedUserData WHERE LocalPath = @p";
                SqlValues.Add(cmd, "@p", localPath);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    found.Add(new MovedUserData(localPath, Guid.Parse(reader.GetString(0)), reader.GetInt64(1) != 0, reader.GetInt64(2), reader.GetInt32(3), SqlValues.ReadTime(reader, "LastPlayed"), reader.GetInt64(5) != 0));
                }
            }

            using var delete = conn.CreateCommand();
            delete.CommandText = "DELETE FROM MovedUserData WHERE LocalPath = @p";
            SqlValues.Add(delete, "@p", localPath);
            delete.ExecuteNonQuery();

            using var left = conn.CreateCommand();
            left.CommandText = "SELECT EXISTS (SELECT 1 FROM MovedUserData)";
            Volatile.Write(ref _waiting, Convert.ToInt64(left.ExecuteScalar(), CultureInfo.InvariantCulture) != 0 ? Some : None);
            return (IReadOnlyList<MovedUserData>)found;
        });
    }
}
