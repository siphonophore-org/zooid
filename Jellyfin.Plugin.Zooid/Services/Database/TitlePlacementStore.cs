#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Remembers which path of a split each title folder is on, so new files for a title always join it there.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class TitlePlacementStore : QueueStoreBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TitlePlacementStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes log entries.</param>
    public TitlePlacementStore(ISyncDatabaseProvider databaseProvider, ILogger<TitlePlacementStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>
    /// Finds the path a title folder is on.
    /// </summary>
    /// <param name="mappingKey">The library mapping's key.</param>
    /// <param name="titleFolder">The title folder's name.</param>
    /// <returns>The path and when the folder last moved, or null when it is not placed yet.</returns>
    public (string Root, DateTime? MovedAt)? Get(string mappingKey, string titleFolder)
    {
        ArgumentNullException.ThrowIfNull(mappingKey);
        ArgumentNullException.ThrowIfNull(titleFolder);
        return Read<(string, DateTime?)?>(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT RootPath, MovedAt FROM TitlePlacements WHERE MappingKey = @m AND TitleFolder = @t";
            SqlValues.Add(cmd, "@m", mappingKey);
            SqlValues.Add(cmd, "@t", titleFolder);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? (reader.GetString(0), reader.IsDBNull(1) ? null : SqlValues.ParseTime(reader.GetString(1))) : null;
        });
    }

    /// <summary>
    /// Reads every placement of a mapping at once.
    /// </summary>
    /// <param name="mappingKey">The library mapping's key.</param>
    /// <returns>Each title folder's path, by folder name.</returns>
    public Dictionary<string, string> All(string mappingKey)
    {
        ArgumentNullException.ThrowIfNull(mappingKey);
        return Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT TitleFolder, RootPath FROM TitlePlacements WHERE MappingKey = @m";
            SqlValues.Add(cmd, "@m", mappingKey);
            var all = new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                all[reader.GetString(0)] = reader.GetString(1);
            }

            return all;
        });
    }

    /// <summary>
    /// Places a title folder on a path, or records that it moved there.
    /// </summary>
    /// <param name="mappingKey">The library mapping's key.</param>
    /// <param name="titleFolder">The title folder's name.</param>
    /// <param name="root">The path.</param>
    /// <param name="movedAt">When it moved, or null for a first placement.</param>
    public void Set(string mappingKey, string titleFolder, string root, DateTime? movedAt)
    {
        ArgumentNullException.ThrowIfNull(mappingKey);
        ArgumentNullException.ThrowIfNull(titleFolder);
        ArgumentNullException.ThrowIfNull(root);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO TitlePlacements (MappingKey, TitleFolder, RootPath, MovedAt) VALUES (@m, @t, @r, @at)
                ON CONFLICT(MappingKey, TitleFolder) DO UPDATE SET RootPath = @r, MovedAt = COALESCE(@at, MovedAt)";
            SqlValues.Add(cmd, "@m", mappingKey);
            SqlValues.Add(cmd, "@t", titleFolder);
            SqlValues.Add(cmd, "@r", root);
            SqlValues.Add(cmd, "@at", movedAt is { } at ? SqlValues.FormatTime(at) : null);
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Forgets every placement of a mapping, when it is removed.
    /// </summary>
    /// <param name="mappingKey">The library mapping's key.</param>
    /// <returns>How many placements were removed.</returns>
    public int Forget(string mappingKey) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM TitlePlacements WHERE MappingKey = @m";
        SqlValues.Add(cmd, "@m", mappingKey);
        return cmd.ExecuteNonQuery();
    });
}
