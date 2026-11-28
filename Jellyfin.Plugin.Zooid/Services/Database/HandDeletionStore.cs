#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Remembers titles a user deleted by hand, so no connection brings them back on its own, whatever version it offers.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HandDeletionStore : QueueStoreBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HandDeletionStore"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes log entries.</param>
    public HandDeletionStore(ISyncDatabaseProvider databaseProvider, ILogger<HandDeletionStore> logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>
    /// Records a title deleted by hand.
    /// </summary>
    /// <param name="localRoot">The path it was under.</param>
    /// <param name="titleFolder">The title folder's name.</param>
    /// <param name="fileId">The File ID of the deleted file, or null.</param>
    /// <param name="at">When it was deleted.</param>
    public void Record(string localRoot, string titleFolder, string? fileId, DateTime at)
    {
        ArgumentNullException.ThrowIfNull(localRoot);
        ArgumentNullException.ThrowIfNull(titleFolder);
        Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO HandDeletions (LocalRoot, TitleFolder, FileId, DeletedAt) VALUES (@r, @t, @f, @at)
                ON CONFLICT(LocalRoot, TitleFolder) DO UPDATE SET FileId = @f, DeletedAt = @at";
            Add(cmd, "@r", localRoot);
            Add(cmd, "@t", titleFolder);
            Add(cmd, "@f", fileId);
            Add(cmd, "@at", Stamp(at));
            cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Checks whether a title was deleted by hand.
    /// </summary>
    /// <param name="localRoot">The path it would go under.</param>
    /// <param name="titleFolder">The title folder's name.</param>
    /// <returns><c>true</c> when it was.</returns>
    public bool WasDeleted(string localRoot, string titleFolder) => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM HandDeletions WHERE LocalRoot = @r AND TitleFolder = @t";
        Add(cmd, "@r", localRoot);
        Add(cmd, "@t", titleFolder);
        return cmd.ExecuteScalar() is not null;
    });

    /// <summary>
    /// Forgets a hand deletion, when the user asks for the title again.
    /// </summary>
    /// <param name="localRoot">The path.</param>
    /// <param name="titleFolder">The title folder's name.</param>
    /// <returns><c>true</c> when one was forgotten.</returns>
    public bool Forget(string localRoot, string titleFolder) => Write(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM HandDeletions WHERE LocalRoot = @r AND TitleFolder = @t";
        Add(cmd, "@r", localRoot);
        Add(cmd, "@t", titleFolder);
        return cmd.ExecuteNonQuery() > 0;
    });
}
