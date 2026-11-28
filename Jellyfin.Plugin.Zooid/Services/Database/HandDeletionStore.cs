#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Remembers files and titles a user deleted by hand, so no connection brings them back on its own, whatever version it offers.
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
    /// Records a file or a whole title deleted by hand.
    /// </summary>
    /// <param name="localRoot">The path it was under.</param>
    /// <param name="titleFolder">The title folder's name for a whole title, or the file's path under the root.</param>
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
    /// Checks whether a file, or the title it belongs to, was deleted by hand.
    /// </summary>
    /// <param name="localRoot">The path it would go under.</param>
    /// <param name="key">Its path under the root, with forward slashes.</param>
    /// <returns><c>true</c> when the file or its title folder was.</returns>
    public bool WasDeleted(string localRoot, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var cut = key.IndexOf('/', StringComparison.Ordinal);
        var title = cut > 0 ? key[..cut] : key;
        return Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM HandDeletions WHERE LocalRoot = @r AND (TitleFolder = @k OR TitleFolder = @t)";
            Add(cmd, "@r", localRoot);
            Add(cmd, "@k", key);
            Add(cmd, "@t", title);
            return cmd.ExecuteScalar() is not null;
        });
    }

    /// <summary>
    /// Reads every hand deletion at once, for a scan that checks many files.
    /// </summary>
    /// <returns>Each deletion as its root and key, joined by a bar.</returns>
    public HashSet<string> All() => Read(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT LocalRoot, TitleFolder FROM HandDeletions";
        var all = new HashSet<string>(StringComparer.Ordinal);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            all.Add(reader.GetString(0) + "|" + reader.GetString(1));
        }

        return all;
    });

    /// <summary>
    /// Checks a deletion set from <see cref="All"/> for a file or its title.
    /// </summary>
    /// <param name="all">The deletions.</param>
    /// <param name="localRoot">The path the file would go under.</param>
    /// <param name="key">Its path under the root, with forward slashes.</param>
    /// <returns><c>true</c> when the file or its title folder was deleted by hand.</returns>
    public static bool Contains(HashSet<string> all, string localRoot, string key)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(key);
        var cut = key.IndexOf('/', StringComparison.Ordinal);
        return all.Contains(localRoot + "|" + key) || (cut > 0 && all.Contains(localRoot + "|" + key[..cut]));
    }

    /// <summary>
    /// Forgets the hand deletions of a file and its title, when the user asks for it again.
    /// </summary>
    /// <param name="localRoot">The path.</param>
    /// <param name="key">The file's path under the root, with forward slashes.</param>
    /// <returns>How many were forgotten.</returns>
    public int Forget(string localRoot, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var cut = key.IndexOf('/', StringComparison.Ordinal);
        var title = cut > 0 ? key[..cut] : key;
        return Write(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM HandDeletions WHERE LocalRoot = @r AND (TitleFolder = @k OR TitleFolder = @t)";
            Add(cmd, "@r", localRoot);
            Add(cmd, "@k", key);
            Add(cmd, "@t", title);
            return cmd.ExecuteNonQuery();
        });
    }
}
