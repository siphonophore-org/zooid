using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Database;

/// <summary>
/// The connection model's stores must keep placements, piece lists, origins, and hand deletions across reads.
/// </summary>
public sealed class ConnectionTablesStoreTests : IDisposable
{
    private static readonly DateTime At = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseTempFolder _folder = new("connection-tables");
    private readonly SyncDatabase _database;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionTablesStoreTests"/> class.
    /// </summary>
    public ConnectionTablesStoreTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    /// <summary>
    /// A placement reads back, and a move keeps the new path and time.
    /// True: every new file of a title joins its folder.
    /// False: a show's episodes could land on different disks.
    /// </summary>
    [Fact]
    public void TitlePlacements_SetGetMove()
    {
        var store = new TitlePlacementStore(new FixedProvider(_database), NullLogger<TitlePlacementStore>.Instance);

        store.Set("m", "Friends", "/disk1", null);
        Assert.Equal(("/disk1", (DateTime?)null), store.Get("m", "Friends"));
        store.Set("m", "Friends", "/disk2", At);
        Assert.Equal(("/disk2", (DateTime?)At), store.Get("m", "Friends"));
        Assert.Equal(1, store.Forget("m"));
        Assert.Null(store.Get("m", "Friends"));
    }

    /// <summary>
    /// A piece list reads back only while the file's size and time are unchanged.
    /// True: a changed file is hashed again.
    /// False: a re-encode would keep its old File ID.
    /// </summary>
    [Fact]
    public async Task PieceLists_StaleWhenFileChanges()
    {
        var store = new PieceListStore(new FixedProvider(_database), NullLogger<PieceListStore>.Instance);
        var list = await PieceList.HashAsync(new MemoryStream(new byte[10]), CancellationToken.None);

        store.Set("/a.mkv", 5, list, At);

        Assert.Equal(list.FileId, store.Get("/a.mkv", 10, 5)?.FileId);
        Assert.Null(store.Get("/a.mkv", 10, 6));
        Assert.Equal("/a.mkv", store.PathOf(list.FileId));
    }

    /// <summary>
    /// An origin reads back, and Holds finds a File ID.
    /// True: an offer of a file already here is skipped.
    /// False: a loop would download the same file again.
    /// </summary>
    [Fact]
    public void FileOrigins_SetGetHolds()
    {
        var store = new FileOriginStore(new FixedProvider(_database), NullLogger<FileOriginStore>.Instance);
        var origin = new FileOrigin("/m/a.mkv", "10-abc", "srv-b", "srv-a", At, At);

        store.Set(origin);

        Assert.Equal(origin, store.Get("/m/a.mkv"));
        Assert.True(store.Holds("10-abc"));
        store.Forget("/m/a.mkv");
        Assert.False(store.Holds("10-abc"));
    }

    /// <summary>
    /// A hand deletion is remembered until forgotten.
    /// True: a title deleted on purpose does not come back from another server.
    /// False: deleted titles would return on the next sync.
    /// </summary>
    [Fact]
    public void HandDeletions_RecordAndForget()
    {
        var store = new HandDeletionStore(new FixedProvider(_database), NullLogger<HandDeletionStore>.Instance);

        store.Record("/m", "Dune (2021)", "1-x", At);

        Assert.True(store.WasDeleted("/m", "Dune (2021)/Dune.mkv"));
        Assert.Equal(1, store.Forget("/m", "Dune (2021)/Dune.mkv"));
        Assert.False(store.WasDeleted("/m", "Dune (2021)"));
    }

    /// <summary>
    /// The whole-table reads match the single lookups, so a scan can check every file from memory.
    /// True: a scan reads deletions and placements once.
    /// False: the cached answer would differ from the stored one.
    /// </summary>
    [Fact]
    public void All_MatchesLookups()
    {
        var deletions = new HandDeletionStore(new FixedProvider(_database), NullLogger<HandDeletionStore>.Instance);
        var placements = new TitlePlacementStore(new FixedProvider(_database), NullLogger<TitlePlacementStore>.Instance);
        deletions.Record("/m", "Dune (2021)", null, At);
        deletions.Record("/m", "Arrival (2016)/a.mkv", null, At);
        placements.Set("k", "Friends", "/disk2", null);

        var all = deletions.All();

        Assert.True(HandDeletionStore.Contains(all, "/m", "Dune (2021)/Dune.mkv"));
        Assert.True(HandDeletionStore.Contains(all, "/m", "Arrival (2016)/a.mkv"));
        Assert.False(HandDeletionStore.Contains(all, "/m", "Arrival (2016)/b.mkv"));
        Assert.Equal("/disk2", placements.All("k")["Friends"]);
    }
}
