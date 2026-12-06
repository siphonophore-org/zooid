using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Database;

/// <summary>
/// The moved user data store must hand each kept watch state back once, and cost a library scan nothing while none waits.
/// </summary>
[Collection(RealTimeCollection.Name)]
public sealed class MovedUserDataStoreTests : IDisposable
{
    private const string Path = "/media/Shows/Friends/S01/e1.mkv";

    private readonly DatabaseTempFolder _folder = new("moveduserdata");
    private readonly SyncDatabase _database;
    private readonly FixedProvider _provider;

    /// <summary>
    /// Initializes a new instance of the <see cref="MovedUserDataStoreTests"/> class.
    /// </summary>
    public MovedUserDataStoreTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        _provider = new FixedProvider(_database);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    private MovedUserDataStore Store() => new(_provider, NullLogger<MovedUserDataStore>.Instance);

    private static MovedUserData State(Guid user) => new(Path, user, true, 0, 2, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), false);

    /// <summary>
    /// A state kept for a file is taken once, after the store had already found nothing waiting.
    /// True: a file moved after a scan still gets its watch state back.
    /// False: users lose their played state when a title folder moves.
    /// </summary>
    [Fact]
    public void Take_AfterAnAddFollowingNothing_ReturnsTheStateOnce()
    {
        var store = Store();
        var user = Guid.NewGuid();

        var before = store.Take(Path);
        store.Add(State(user));
        var taken = store.Take(Path);
        var again = store.Take(Path);

        Assert.Empty(before);
        Assert.Equal(user, Assert.Single(taken).UserId);
        Assert.Empty(again);
    }

    /// <summary>
    /// A state kept before a restart is found by a new store.
    /// True: a move that finished just before Jellyfin stopped still puts the state back.
    /// False: watch state kept on disk is never read again.
    /// </summary>
    [Fact]
    public void Take_StateKeptBeforeARestart_IsFound()
    {
        var user = Guid.NewGuid();
        Store().Add(State(user));

        var taken = Store().Take(Path);

        Assert.Equal(user, Assert.Single(taken).UserId);
    }

    /// <summary>
    /// With nothing waiting, a take returns while another write holds the database.
    /// True: each item a library scan adds costs no wait on the sync database.
    /// False: Jellyfin's scan stalls behind every long write a sync makes.
    /// </summary>
    [Fact]
    public async Task Take_NothingWaiting_DoesNotWaitOnTheWriteLock()
    {
        var store = Store();
        store.Take(Path);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var probe = new QueueStoreProbe(_provider, NullLogger.Instance);
        var holder = Task.Run(() => probe.RunWrite(_ => { held.Set(); release.Wait(TimeSpan.FromSeconds(10)); }));
        held.Wait(TimeSpan.FromSeconds(10));

        var take = Task.Run(() => store.Take(Path));
        var returned = await Task.WhenAny(take, Task.Delay(TimeSpan.FromSeconds(2))) == take;
        release.Set();
        await holder;
        var taken = await take;

        Assert.True(returned);
        Assert.Empty(taken);
    }
}
