using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.PeopleSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.PeopleSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Database;

/// <summary>
/// The one upsert every sync table writes with. An Ignored row must survive every scan as the user
/// left it, and a synced hash must not be wiped by a scan that does not know it.
/// </summary>
public sealed class UpsertBuilderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SyncDatabase _database;

    public UpsertBuilderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "zooid-upsert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _tempDir);
    }

    public void Dispose()
    {
        _database.Dispose();
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static SyncItem Content(SyncStatus status, int retries, string? reason) => new()
    {
        SourceLibraryId = "lib",
        LocalLibraryId = "local",
        SourceItemId = "item-1",
        SourcePath = "/src/a.mkv",
        SourceCreateDate = DateTime.UtcNow,
        LocalPath = "/local/a.mkv",
        Status = status,
        StatusDate = DateTime.UtcNow,
        RetryCount = retries,
        Reason = reason
    };

    /// <summary>
    /// A scan over an Ignored content row keeps its status, reason, and retry count.
    /// True: Content behaves like every other table.
    /// False: the retry count of an Ignored row was overwritten by each scan, unlike the other tables.
    /// </summary>
    [Fact]
    public void Content_IgnoredRow_KeepsItsBookkeeping()
    {
        var manager = new ContentSyncTableManager(new FixedProvider(_database), NullLogger<ContentSyncTableManager>.Instance);
        manager.Upsert(Content(SyncStatus.Ignored, retries: 4, reason: "user said no"));

        manager.Upsert(Content(SyncStatus.Queued, retries: 0, reason: null));

        var row = manager.GetByKey("item-1")!;
        Assert.Equal(SyncStatus.Ignored, row.Status);
        Assert.Equal(4, row.RetryCount);
        Assert.Equal("user said no", row.Reason);
    }

    /// <summary>
    /// A scan over a row that is not Ignored takes the new status, retry count, and reason.
    /// True: an errored row is requeued with a clean retry count.
    /// False: a row would keep its old error after being requeued.
    /// </summary>
    [Fact]
    public void Content_NonIgnoredRow_TakesTheNewValues()
    {
        var manager = new ContentSyncTableManager(new FixedProvider(_database), NullLogger<ContentSyncTableManager>.Instance);
        manager.Upsert(Content(SyncStatus.Errored, retries: 2, reason: "timed out"));

        manager.Upsert(Content(SyncStatus.Queued, retries: 0, reason: null));

        var row = manager.GetByKey("item-1")!;
        Assert.Equal(SyncStatus.Queued, row.Status);
        Assert.Equal(0, row.RetryCount);
        Assert.Null(row.Reason);
    }

    /// <summary>A synced hash survives a write that does not carry one.</summary>
    [Fact]
    public void People_SyncedHash_SurvivesAWriteWithoutOne()
    {
        var manager = new PeopleSyncTableManager(new FixedProvider(_database), NullLogger<PeopleSyncTableManager>.Instance);
        var person = new PeopleSyncItem { PersonName = "Jane", Status = SyncStatus.Synced, StatusDate = DateTime.UtcNow };
        person.Metadata.SyncedHash = "abc";
        manager.Upsert(person);

        var rescanned = new PeopleSyncItem { PersonName = "Jane", Status = SyncStatus.Queued, StatusDate = DateTime.UtcNow };
        manager.Upsert(rescanned);

        Assert.Equal("abc", manager.GetByKey("Jane")!.Metadata.SyncedHash);
    }

    /// <summary>
    /// A second write to the same key columns updates the other columns of the one row.
    /// True: an upsert conflicts on its keys and never adds a duplicate row.
    /// False: the second write would fail on the key or add a second row.
    /// </summary>
    [Fact]
    public void Execute_SameKeyTwice_UpdatesTheOneRow()
    {
        using var connection = MemoryTable();

        new UpsertBuilder("T").Key("A", 1).Key("B", 2).Set("C", 3).Execute(connection);
        new UpsertBuilder("T").Key("A", 1).Key("B", 2).Set("C", 4).Execute(connection);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), MAX(C) FROM T";
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal((1L, 4L), (reader.GetInt64(0), reader.GetInt64(1)));
    }

    /// <summary>
    /// An upsert with no key column is refused before it runs.
    /// True: a missing key fails where the statement is built.
    /// False: an upsert with no conflict target would insert a duplicate row on every write.
    /// </summary>
    [Fact]
    public void Execute_WithoutAKey_IsRefused()
    {
        using var connection = MemoryTable();

        Assert.Throws<InvalidOperationException>(() => new UpsertBuilder("T").Set("C", 3).Execute(connection));
    }

    private static SqliteConnection MemoryTable()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE T (A INTEGER, B INTEGER, C INTEGER, UNIQUE(A, B))";
        cmd.ExecuteNonQuery();
        return connection;
    }
}
