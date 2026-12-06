using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Files;

/// <summary>
/// The piece hasher must keep hashing the files it is asked for, whatever one file's failure.
/// </summary>
[Collection(RealTimeCollection.Name)]
public sealed class PieceHasherTests : IDisposable
{
    private readonly DatabaseTempFolder _folder = new("piecehasher");
    private readonly SyncDatabase _database;
    private readonly PieceListStore _store;

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceHasherTests"/> class.
    /// </summary>
    public PieceHasherTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        _store = new PieceListStore(new FixedProvider(_database), NullLogger<PieceListStore>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    /// <summary>
    /// A file whose piece list cannot be saved is skipped, and the next file is still hashed.
    /// True: a database error on one file leaves hashing running for every connection.
    /// False: the error ends the hasher, connections wait on piece lists forever, and the host may stop.
    /// </summary>
    [Fact]
    public async Task Hashing_OneListCannotBeSaved_TheNextFileIsStillHashed()
    {
        var refused = File("refused.mkv");
        var next = File("next.mkv");
        _folder.Run("CREATE TRIGGER RefuseOne BEFORE INSERT ON PieceLists WHEN NEW.Path LIKE '%refused.mkv' BEGIN SELECT RAISE(ABORT, 'refused'); END");
        using var hasher = new PieceHasher(_store, NullLogger<PieceHasher>.Instance);
        hasher.ListFor(refused);
        hasher.ListFor(next);

        await hasher.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (hasher.ListFor(next) is null && DateTime.UtcNow < deadline && !hasher.ExecuteTask!.IsCompleted)
        {
            await Task.Delay(20);
        }

        var hashed = hasher.ListFor(next);
        var faulted = hasher.ExecuteTask!.IsFaulted;
        await hasher.StopAsync(CancellationToken.None);

        Assert.False(faulted);
        Assert.NotNull(hashed);
        Assert.Null(hasher.ListFor(refused));
    }

    /// <summary>Writes a small file in the test folder and opens the database the store uses.</summary>
    private string File(string name)
    {
        var path = Path.Combine(_folder.DataPath, name);
        System.IO.File.WriteAllBytes(path, new byte[1000]);
        _store.Get(path, 0, 0);
        return path;
    }
}
