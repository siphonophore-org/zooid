using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Siphonophore.Stolon;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Database;

/// <summary>
/// The database must open or create its file in its own folder, keep what it holds across restarts, set a corrupt file aside without losing it, and refuse use once disposed.
/// </summary>
public sealed class SyncDatabaseTests : IDisposable
{
    private static readonly ScanWatermark Mark = new("scope", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

    private readonly DatabaseTempFolder _folder = new("database");

    /// <inheritdoc/>
    public void Dispose() => _folder.Dispose();

    /// <summary>
    /// The constructor refuses a missing logger or data folder.
    /// True: a bad registration fails at once.
    /// False: the database would be created under a null path.
    /// </summary>
    [Fact]
    public void Constructor_MissingArgument_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new SyncDatabase(null!, _folder.DataPath));
        Assert.Throws<ArgumentNullException>(() => new SyncDatabase(NullLogger<SyncDatabase>.Instance, null!));
    }

    /// <summary>
    /// A first start creates the file in a folder of its own under the data folder, at the current schema.
    /// True: a fresh install has a database every store can use.
    /// False: the first query would fail on a missing file or table.
    /// </summary>
    [Fact]
    public void Constructor_EmptyDataFolder_CreatesTheDatabaseAtTheCurrentSchema()
    {
        using (new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath))
        {
        }

        Assert.True(File.Exists(_folder.DatabaseFile));
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder.DatabaseFile};Mode=ReadOnly;Pooling=False");
        conn.Open();
        Assert.Equal(SyncSchema.CurrentSchemaVersion, Siphonophore.Stolon.DatabaseSchema.GetVersion(conn));
    }

    /// <summary>
    /// A database from a schema too old to bring forward is kept as an .older-* backup, and a fresh one starts at the current schema.
    /// True: the plugin starts with a working database and the old file stays on disk.
    /// False: the old layout would be used and every query on a missing table would fail.
    /// </summary>
    /// <param name="version">The older schema.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Constructor_OlderSchema_SetsItAsideAndStartsFresh(int version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder.DatabaseFile)!);
        using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder.DatabaseFile};Pooling=False"))
        {
            old.Open();
            using var cmd = old.CreateCommand();
            cmd.CommandText = "CREATE TABLE SyncItems (Id INTEGER PRIMARY KEY, ServerKey TEXT); INSERT INTO SyncItems (ServerKey) VALUES ('old');";
            cmd.ExecuteNonQuery();
            Siphonophore.Stolon.DatabaseSchema.Stamp(old, version, version);
        }

        using (new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath))
        {
        }

        Assert.Single(Directory.GetFiles(_folder.DatabaseFolder, "sync.db.older-*"));
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder.DatabaseFile};Mode=ReadOnly;Pooling=False");
        conn.Open();
        Assert.Equal(SyncSchema.CurrentSchemaVersion, Siphonophore.Stolon.DatabaseSchema.GetVersion(conn));
        using var count = conn.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM SyncItems";
        Assert.Equal(0L, (long)count.ExecuteScalar()!);
    }

    /// <summary>
    /// A database of schema 3, the one 12.4.6.0 writes, gets the two columns for converted copies and keeps its rows.
    /// True: an update keeps what is tracked, so nothing is downloaded or removed again.
    /// False: every row would be lost, or every read would fail on a missing column.
    /// </summary>
    [Fact]
    public void Constructor_SchemaThree_IsBroughtForwardWithItsRows()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder.DatabaseFile)!);
        using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder.DatabaseFile};Pooling=False"))
        {
            old.Open();
            SyncSchema.Create(old);
            using var cmd = old.CreateCommand();
            cmd.CommandText = @"ALTER TABLE SyncItems DROP COLUMN ConvertedSize; ALTER TABLE SyncItems DROP COLUMN ConvertedFrom; ALTER TABLE SyncItems DROP COLUMN Conversion;
                INSERT INTO SyncItems (SourceLibraryId, LocalLibraryId, SourceItemId, SourcePath, SourceSize, SourceCreateDate, LocalPath, Status, StatusDate, RetryCount)
                VALUES ('lib', 'here', 'a', '/src/a.mkv', 7, '2026-01-01T00:00:00Z', '/here/a.mkv', 2, '2026-01-01T00:00:00Z', 0);";
            cmd.ExecuteNonQuery();
            Siphonophore.Stolon.DatabaseSchema.Stamp(old, 3, 2);
        }

        using (var database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath))
        {
            var row = new Jellyfin.Plugin.Zooid.Services.ContentSync.Tables.ContentSyncTableManager(new FixedProvider(database), NullLogger<Jellyfin.Plugin.Zooid.Services.ContentSync.Tables.ContentSyncTableManager>.Instance).GetByKey("a");

            Assert.Equal(7, row!.SourceSize);
            Assert.False(row.IsConverted);
            Assert.Equal(0, row.ConvertedFrom);
            Assert.Null(row.Conversion);
        }

        Assert.Empty(Directory.GetFiles(_folder.DatabaseFolder, "sync.db.older-*"));
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder.DatabaseFile};Mode=ReadOnly;Pooling=False");
        conn.Open();
        Assert.Equal(SyncSchema.CurrentSchemaVersion, Siphonophore.Stolon.DatabaseSchema.GetVersion(conn));
    }

    /// <summary>
    /// A data folder whose path holds a semicolon, a quote, and a space still opens.
    /// True: the path is passed to SQLite as one value.
    /// False: such a folder would break the connection string apart, and the plugin could not start there.
    /// </summary>
    [Fact]
    public void Constructor_DataFolderWithConnectionStringCharacters_StillOpens()
    {
        var odd = Path.Combine(_folder.DataPath, "da ta;Mode=Memory'x");

        using (var database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, odd))
        {
            Store(database).Set("content", "a", Mark);
        }

        Assert.True(File.Exists(Path.Combine(odd, "zooid", "sync.db")));
    }

    /// <summary>
    /// Rows written before a restart are there after it.
    /// True: tracking survives a Jellyfin restart.
    /// False: every restart would start every sync type from nothing.
    /// </summary>
    [Fact]
    public void Constructor_ExistingDatabase_KeepsItsRows()
    {
        using (var first = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath))
        {
            Store(first).Set("content", "a", Mark);
        }

        using var second = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);

        Assert.Equal(Mark, Store(second).Get("content", "a"));
    }

    /// <summary>
    /// A file that is not a database is moved aside whole as a corrupt backup, and a fresh database takes its place.
    /// True: the plugin starts again, and the damaged file is kept for recovery.
    /// False: a corrupt file would stop the plugin for good, or be deleted with the rows it still held.
    /// </summary>
    [Fact]
    public void Constructor_CorruptFile_SetsItAsideAndStartsFresh()
    {
        var garbage = Enumerable.Range(0, 4096).Select(i => (byte)(i * 31)).ToArray();
        Directory.CreateDirectory(_folder.DatabaseFolder);
        File.WriteAllBytes(_folder.DatabaseFile, garbage);

        using var database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);

        var backup = Assert.Single(Directory.GetFiles(_folder.DatabaseFolder, "sync.db.corrupt-*"));
        Assert.Equal(garbage, File.ReadAllBytes(backup));
        Assert.Null(Store(database).Get("content", "a"));
        using var raw = _folder.Raw();
        Assert.Equal(SyncSchema.CurrentSchemaVersion, DatabaseSchema.GetVersion(raw));
    }

    /// <summary>
    /// A reset drops every row and leaves a usable database at the current schema, with no backup.
    /// True: Reset forgets tracking and the next scan starts clean.
    /// False: old rows would survive a reset, or the stores would fail after it.
    /// </summary>
    [Fact]
    public void ResetDatabase_WithRows_LeavesAnEmptyUsableDatabase()
    {
        using var database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        var store = Store(database);
        store.Set("content", "a", Mark);

        database.ResetDatabase();
        var afterReset = store.Get("content", "a");
        store.Set("content", "b", Mark);

        Assert.Null(afterReset);
        Assert.Equal(Mark, store.Get("content", "b"));
        Assert.Equal(new[] { "sync.db" }, Directory.GetFiles(_folder.DatabaseFolder).Select(Path.GetFileName).Where(n => !n!.EndsWith("-wal", StringComparison.Ordinal) && !n.EndsWith("-shm", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A disposed database refuses reads, writes, and a reset, and disposing twice is harmless.
    /// True: a store used during shutdown fails cleanly.
    /// False: a late write would reopen the file after Jellyfin released it, or shutdown would throw.
    /// </summary>
    [Fact]
    public void Dispose_ThenUse_ThrowsObjectDisposed()
    {
        var database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        var store = Store(database);

        database.Dispose();
        database.Dispose();

        Assert.Throws<ObjectDisposedException>(() => store.Get("content", "a"));
        Assert.Throws<ObjectDisposedException>(() => store.Set("content", "a", Mark));
        Assert.Throws<ObjectDisposedException>(() => database.ResetDatabase());
    }

    /// <summary>
    /// More reads than there are read connections all finish with the right answer.
    /// True: the dashboard's polling and a scan's lookups share the read connections.
    /// False: a burst of reads would deadlock or fail once the connections ran out.
    /// </summary>
    [Fact]
    public void Reads_MoreThanTheReadConnections_AllComplete()
    {
        using var database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        var store = Store(database);
        store.Set("content", "a", Mark);

        var results = Enumerable.Range(0, SyncDatabase.MaxReadConnections * 8)
            .AsParallel()
            .WithDegreeOfParallelism(SyncDatabase.MaxReadConnections * 2)
            .Select(_ => store.Get("content", "a"))
            .ToList();

        Assert.Equal(SyncDatabase.MaxReadConnections * 8, results.Count);
        Assert.All(results, r => Assert.Equal(Mark, r));
    }

    private static ScanWatermarkStore Store(SyncDatabase database)
        => new(new FixedProvider(database), NullLogger<ScanWatermarkStore>.Instance);
}
