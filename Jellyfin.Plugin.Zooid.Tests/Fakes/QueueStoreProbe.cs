using System;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Opens the protected members of <see cref="QueueStoreBase"/> to a test, changing nothing about them.
/// </summary>
public sealed class QueueStoreProbe : QueueStoreBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="QueueStoreProbe"/> class.
    /// </summary>
    /// <param name="databaseProvider">Opens the database the probe runs on.</param>
    /// <param name="logger">The logger the base keeps.</param>
    public QueueStoreProbe(ISyncDatabaseProvider databaseProvider, ILogger logger)
        : base(databaseProvider, logger)
    {
    }

    /// <summary>Gets the logger the base keeps.</summary>
    public ILogger KeptLogger => Logger;

    /// <summary>Runs a read through the base.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="read">The statements to run.</param>
    /// <returns>The result.</returns>
    public T RunRead<T>(Func<SqliteConnection, T> read) => Read(read);

    /// <summary>Runs a write that returns a value through the base.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="write">The statements to run.</param>
    /// <returns>The result.</returns>
    public T RunWrite<T>(Func<SqliteConnection, T> write) => Write(write);

    /// <summary>Runs a write through the base.</summary>
    /// <param name="write">The statements to run.</param>
    public void RunWrite(Action<SqliteConnection> write) => Write(write);
}
