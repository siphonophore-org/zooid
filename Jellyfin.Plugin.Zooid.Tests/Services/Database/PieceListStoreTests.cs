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
/// The piece list store must give back a list only while its file is unchanged.
/// </summary>
public sealed class PieceListStoreTests : IDisposable
{
    private static readonly DateTime At = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseTempFolder _folder = new("pieceliststore");
    private readonly SyncDatabase _database;

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceListStoreTests"/> class.
    /// </summary>
    public PieceListStoreTests()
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

}
