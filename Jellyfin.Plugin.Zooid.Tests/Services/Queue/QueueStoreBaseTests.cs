using System;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// The queue store base opens the database on first use and runs reads and writes on it.
/// </summary>
public sealed class QueueStoreBaseTests : IDisposable
{
    private readonly QueueTestDatabase _db = new();

    /// <inheritdoc/>
    public void Dispose() => _db.Dispose();

    /// <summary>
    /// A missing provider or logger is refused at construction.
    /// True: a wiring mistake fails at startup.
    /// False: it fails on the first hint, with nothing to say why.
    /// </summary>
    [Fact]
    public void Constructor_NullArgument_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new QueueStoreProbe(null!, NullLogger.Instance));
        Assert.Throws<ArgumentNullException>(() => new QueueStoreProbe(_db.Provider, null!));
    }

    /// <summary>
    /// The database is not opened until a call needs it.
    /// True: a database that cannot be opened fails the call that needs it, not the plugin's startup.
    /// False: one bad database file stops Jellyfin from loading the plugin at all.
    /// </summary>
    [Fact]
    public void Constructor_BeforeAnyCall_DoesNotOpenTheDatabase()
    {
        var (provider, stub) = InterfaceStub.Create<ISyncDatabaseProvider>();
        stub.Answer("get_Database", _ => _db.Database);

        var probe = new QueueStoreProbe(provider, NullLogger.Instance);
        var before = stub.Calls.Count;
        probe.RunRead(conn => 0);

        Assert.Equal(0, before);
        Assert.NotEmpty(stub.Calls);
    }

    /// <summary>
    /// The logger given at construction is the one the store keeps.
    /// True: a store's failures are written under its own name.
    /// False: they are lost or written under another store's name.
    /// </summary>
    [Fact]
    public void Logger_AfterConstruction_IsTheOneGiven()
    {
        var probe = new QueueStoreProbe(_db.Provider, NullLogger.Instance);

        Assert.Same(NullLogger.Instance, probe.KeptLogger);
    }

    /// <summary>
    /// A read or write with no statements is refused.
    /// True: a caller's mistake is named at once.
    /// False: it surfaces as a null reference while the write lock is held.
    /// </summary>
    [Fact]
    public void ReadAndWrite_NullDelegate_Throw()
    {
        var probe = new QueueStoreProbe(_db.Provider, NullLogger.Instance);

        Assert.Throws<ArgumentNullException>(() => probe.RunRead<int>(null!));
        Assert.Throws<ArgumentNullException>(() => probe.RunWrite<int>(null!));
        Assert.Throws<ArgumentNullException>(() => probe.RunWrite((Action<Microsoft.Data.Sqlite.SqliteConnection>)null!));
    }

    /// <summary>
    /// A write returns its value, and a read on the read connection sees what was written.
    /// True: a count of changed rows reaches the caller and the dashboard reads current rows.
    /// False: writes are invisible to readers, or their counts are lost.
    /// </summary>
    [Fact]
    public void Write_ThenRead_SeesTheWrittenRow()
    {
        var probe = new QueueStoreProbe(_db.Provider, NullLogger.Instance);

        var written = probe.RunWrite(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO ObjectVersions (Kind, Key, ServerId, Timestamp) VALUES (1, 'probe', 'server', @at)";
            SqlValues.Add(cmd, "@at", SqlValues.FormatTime(new DateTime(2026, 10, 3, 12, 0, 0, DateTimeKind.Utc)));
            return cmd.ExecuteNonQuery();
        });
        var read = probe.RunRead(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM ObjectVersions WHERE Key = 'probe'";
            return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        });

        Assert.Equal(1, written);
        Assert.Equal(1, read);
    }

    /// <summary>
    /// A write that returns nothing still runs on the write connection.
    /// True: a plain update lands.
    /// False: the overload without a result silently does nothing.
    /// </summary>
    [Fact]
    public void Write_WithoutAResult_RunsTheStatements()
    {
        var probe = new QueueStoreProbe(_db.Provider, NullLogger.Instance);

        probe.RunWrite(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO ObjectVersions (Kind, Key, ServerId, Timestamp) VALUES (1, 'plain', 'server', '2026-10-03T12:00:00.0000000Z')";
            cmd.ExecuteNonQuery();
        });

        var read = probe.RunRead(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ServerId FROM ObjectVersions WHERE Key = 'plain'";
            return cmd.ExecuteScalar() as string;
        });
        Assert.Equal("server", read);
    }
}
