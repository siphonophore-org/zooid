#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Records where each file this server took came from: its File ID, the connection it came through, and the server it was first added on.
/// It decides conflicts between versions and stops a file going back where it came from.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class FileOriginStore : QueueStoreBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FileOriginStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes log entries.</param>
    public FileOriginStore(ISyncDatabaseProvider databaseProvider, ILogger<FileOriginStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>
    /// Records a file this server took.
    /// </summary>
    /// <param name="origin">The record.</param>
    public void Set(FileOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO FileOrigins (LocalPath, FileId, CameFrom, OriginServerId, AddedAtOrigin, HeldSince) VALUES (@p, @f, @c, @o, @a, @h)
                ON CONFLICT(LocalPath) DO UPDATE SET FileId = @f, CameFrom = @c, OriginServerId = @o, AddedAtOrigin = @a, HeldSince = @h";
            Add(cmd, "@p", origin.LocalPath);
            Add(cmd, "@f", origin.FileId);
            Add(cmd, "@c", origin.CameFrom);
            Add(cmd, "@o", origin.OriginServerId);
            Add(cmd, "@a", origin.AddedAtOrigin is { } added ? Stamp(added) : null);
            Add(cmd, "@h", Stamp(origin.HeldSince));
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Finds the record of a local file.
    /// </summary>
    /// <param name="localPath">The file's path here.</param>
    /// <returns>The record, or null when this server did not take it.</returns>
    public FileOrigin? Get(string localPath) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT LocalPath, FileId, CameFrom, OriginServerId, AddedAtOrigin, HeldSince FROM FileOrigins WHERE LocalPath = @p";
        Add(cmd, "@p", localPath);
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? new FileOrigin(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), Time(reader, "AddedAtOrigin"), Unstamp(reader.GetString(5)))
            : null;
    });

    /// <summary>
    /// Checks whether this server holds a file with a File ID.
    /// </summary>
    /// <param name="fileId">The File ID.</param>
    /// <returns><c>true</c> when it does.</returns>
    public bool Holds(string fileId) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM FileOrigins WHERE FileId = @f LIMIT 1";
        Add(cmd, "@f", fileId);
        return cmd.ExecuteScalar() is not null;
    });

    /// <summary>
    /// Forgets a local file's record, when the file is gone.
    /// </summary>
    /// <param name="localPath">The file's path here.</param>
    public void Forget(string localPath) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM FileOrigins WHERE LocalPath = @p";
        Add(cmd, "@p", localPath);
        cmd.ExecuteNonQuery();
    });
}
