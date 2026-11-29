#pragma warning disable CA2100 // SQL is internal and parameterized.
using System;
using Jellyfin.Plugin.Zooid.Services.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Runs reads and writes for the queue tables, with every write under the sync database's one write lock.
/// The workers and the controllers therefore never interleave statements on the write connection.
/// </summary>
public abstract class QueueStoreBase
{
    private readonly ISyncDatabaseProvider _databaseProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="QueueStoreBase"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the sync database on first use.</param>
    /// <param name="logger">Writes the store's log entries.</param>
    protected QueueStoreBase(ISyncDatabaseProvider databaseProvider, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(databaseProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _databaseProvider = databaseProvider;
        Logger = logger;
    }

    /// <summary>
    /// Gets the database, which opens on first use so one that cannot be opened fails the call that needs it.
    /// </summary>
    protected SyncDatabase Database => _databaseProvider.Database;

    /// <summary>Gets the logger.</summary>
    protected ILogger Logger { get; }

    /// <summary>Runs a read on a read connection, beside any write in progress.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="read">The statements to run on the read connection.</param>
    /// <returns>The result.</returns>
    protected T Read<T>(Func<SqliteConnection, T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return Database.RunRead(read);
    }

    /// <summary>Runs a write that returns a value, such as a count of deleted rows, under the write lock.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="write">The statements to run on the write connection.</param>
    /// <returns>Its result.</returns>
    protected T Write<T>(Func<SqliteConnection, T> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        lock (Database.WriteLock)
        {
            return write(Database.Connection);
        }
    }

    /// <summary>Runs a write under the write lock.</summary>
    /// <param name="write">The statements to run on the write connection.</param>
    protected void Write(Action<SqliteConnection> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        lock (Database.WriteLock)
        {
            write(Database.Connection);
        }
    }
}
