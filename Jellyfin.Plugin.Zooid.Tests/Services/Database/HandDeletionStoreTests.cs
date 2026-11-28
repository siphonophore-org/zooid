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
/// The hand deletion store must remember deleted files and titles until they are asked for again.
/// </summary>
public sealed class HandDeletionStoreTests : IDisposable
{
    private static readonly DateTime At = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseTempFolder _folder = new("handdeletionstore");
    private readonly SyncDatabase _database;

    /// <summary>
    /// Initializes a new instance of the <see cref="HandDeletionStoreTests"/> class.
    /// </summary>
    public HandDeletionStoreTests()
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
