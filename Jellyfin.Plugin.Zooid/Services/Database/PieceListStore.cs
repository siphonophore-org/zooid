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
            Add(cmd, "@p", path);
            Add(cmd, "@s", size);
            Add(cmd, "@m", modifiedTicks);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? PieceList.FromBytes(size, (byte[])reader.GetValue(1), reader.GetString(0)) : null;
        });
    }

    /// <summary>
    /// Finds a held file by its File ID.
    /// </summary>
    /// <param name="fileId">The File ID.</param>
    /// <returns>The path of a file with that ID, or null.</returns>
    public string? PathOf(string fileId) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Path FROM PieceLists WHERE FileId = @f LIMIT 1";
        Add(cmd, "@f", fileId);
        return cmd.ExecuteScalar() as string;
    });

    /// <summary>
    /// Saves a file's piece list.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <param name="modifiedTicks">Its modified time, in ticks.</param>
    /// <param name="list">The piece list.</param>
    /// <param name="at">When it was made.</param>
    public void Set(string path, long modifiedTicks, PieceList list, DateTime at)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(list);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO PieceLists (Path, Size, ModifiedTicks, FileId, Pieces, MadeAt) VALUES (@p, @s, @m, @f, @b, @at)
                ON CONFLICT(Path) DO UPDATE SET Size = @s, ModifiedTicks = @m, FileId = @f, Pieces = @b, MadeAt = @at";
            Add(cmd, "@p", path);
            Add(cmd, "@s", list.Size);
            Add(cmd, "@m", modifiedTicks);
            Add(cmd, "@f", list.FileId);
            Add(cmd, "@b", list.ToBytes());
            Add(cmd, "@at", Stamp(at));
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
        Add(cmd, "@p", path);
        cmd.ExecuteNonQuery();
    });
}
