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
/// The placement store must keep each title folder on its path across reads.
/// </summary>
public sealed class TitlePlacementStoreTests : IDisposable
{
    private static readonly DateTime At = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseTempFolder _folder = new("titleplacementstore");
    private readonly SyncDatabase _database;

    /// <summary>
    /// Initializes a new instance of the <see cref="TitlePlacementStoreTests"/> class.
    /// </summary>
    public TitlePlacementStoreTests()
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

}
