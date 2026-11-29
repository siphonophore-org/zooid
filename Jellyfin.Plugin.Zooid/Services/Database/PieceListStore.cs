#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Keeps the piece list of each file this server holds, by path, size, and modified time, so a file is hashed once.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class PieceListStore : QueueStoreBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PieceListStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes log entries.</param>
    public PieceListStore(ISyncDatabaseProvider databaseProvider, ILogger<PieceListStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>
    /// Finds a file's piece list, when the file has not changed since it was hashed.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <param name="size">Its size now.</param>
    /// <param name="modifiedTicks">Its modified time now, in ticks.</param>
    /// <returns>The list, or null when it is missing or stale.</returns>
    public PieceList? Get(string path, long size, long modifiedTicks)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FileId, Pieces FROM PieceLists WHERE Path = @p AND Size = @s AND ModifiedTicks = @m";
            SqlValues.Add(cmd, "@p", path);
            SqlValues.Add(cmd, "@s", size);
            SqlValues.Add(cmd, "@m", modifiedTicks);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? PieceList.FromBytes(size, (byte[])reader.GetValue(1), reader.GetString(0)) : null;
        });
    }

    /// <summary>
    /// Saves a file's piece list.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <param name="modifiedTicks">Its modified time, in ticks.</param>
    /// <param name="list">The piece list.</param>
    public void Set(string path, long modifiedTicks, PieceList list)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(list);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO PieceLists (Path, Size, ModifiedTicks, FileId, Pieces) VALUES (@p, @s, @m, @f, @b)
                ON CONFLICT(Path) DO UPDATE SET Size = @s, ModifiedTicks = @m, FileId = @f, Pieces = @b";
            SqlValues.Add(cmd, "@p", path);
            SqlValues.Add(cmd, "@s", list.Size);
            SqlValues.Add(cmd, "@m", modifiedTicks);
            SqlValues.Add(cmd, "@f", list.FileId);
            SqlValues.Add(cmd, "@b", list.ToBytes());
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Forgets a file's piece list.
    /// </summary>
    /// <param name="path">The file's path.</param>
    public void Forget(string path) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM PieceLists WHERE Path = @p";
        SqlValues.Add(cmd, "@p", path);
        cmd.ExecuteNonQuery();
    });
}
