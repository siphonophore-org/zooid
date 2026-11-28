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
/// The origin store must keep where each copy came from.
/// </summary>
public sealed class FileOriginStoreTests : IDisposable
{
    private static readonly DateTime At = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseTempFolder _folder = new("fileoriginstore");
    private readonly SyncDatabase _database;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileOriginStoreTests"/> class.
    /// </summary>
    public FileOriginStoreTests()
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

}
