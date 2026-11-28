using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// A folder move must land the whole title on the new path, point its rows there, and leave nothing half moved.
/// </summary>
public sealed class FolderMoverTests : IDisposable
{
    private readonly DatabaseTempFolder _folder = new("folder-mover");
    private readonly SyncDatabase _database;
    private readonly string _disks = Path.Combine(Path.GetTempPath(), "zooid-move-" + Guid.NewGuid().ToString("N"));
    private readonly ContentSyncTableManager _content;
    private readonly TitlePlacementStore _placements;
    private readonly FolderMover _mover;

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderMoverTests"/> class.
    /// </summary>
    public FolderMoverTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        var provider = new FixedProvider(_database);
        _content = new ContentSyncTableManager(provider, NullLogger<ContentSyncTableManager>.Instance);
        _placements = new TitlePlacementStore(provider, NullLogger<TitlePlacementStore>.Instance);
        var users = InterfaceStub.Create<IUserManager>();
        users.Stub.Answer(nameof(IUserManager.GetUsers), _ => Array.Empty<User>());
        _mover = new FolderMover(InterfaceStub.Create<ILibraryManager>().Proxy, users.Proxy, InterfaceStub.Create<IUserDataManager>().Proxy, _content, _placements, new MovedUserDataStore(provider, NullLogger<MovedUserDataStore>.Instance), new ManualTimeProvider(), NullLogger<FolderMover>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
        if (Directory.Exists(_disks))
        {
            Directory.Delete(_disks, true);
        }
    }

    /// <summary>
    /// The whole folder moves, its rows follow, and the placement records the new path.
    /// True: a show that outgrew its disk keeps working from the new one.
    /// False: files, rows, and placement would disagree.
    /// </summary>
    [Fact]
    public async Task MoveAsync_MovesFolderRowsAndPlacement()
    {
        var from = Path.Combine(_disks, "a");
        var to = Path.Combine(_disks, "b");
        Directory.CreateDirectory(Path.Combine(from, "Friends", "S01"));
        Directory.CreateDirectory(to);
        File.WriteAllText(Path.Combine(from, "Friends", "S01", "e1.mkv"), "episode");
        _content.Upsert(new SyncItem { SourceItemId = "e1", SourceLibraryId = "tv", LocalLibraryId = "tv", SourcePath = "/src/Friends/S01/e1.mkv", LocalPath = Path.Combine(from, "Friends", "S01", "e1.mkv"), Status = Jellyfin.Plugin.Zooid.Models.Common.SyncStatus.Synced, StatusDate = DateTime.UtcNow });

        var moved = await _mover.MoveAsync("m", "Friends", from, to, CancellationToken.None);

        Assert.True(moved);
        Assert.False(Directory.Exists(Path.Combine(from, "Friends")));
        Assert.Equal("episode", File.ReadAllText(Path.Combine(to, "Friends", "S01", "e1.mkv")));
        Assert.Equal(Path.Combine(to, "Friends", "S01", "e1.mkv"), _content.GetBySourceItemId("e1")!.LocalPath);
        Assert.Equal(to, _placements.Get("m", "Friends")!.Value.Root);
    }

    /// <summary>
    /// A folder already on the target is never overwritten.
    /// True: two titles with one name never merge.
    /// False: a move could overwrite another title's files.
    /// </summary>
    [Fact]
    public async Task MoveAsync_TargetExists_Refused()
    {
        var from = Path.Combine(_disks, "a");
        var to = Path.Combine(_disks, "b");
        Directory.CreateDirectory(Path.Combine(from, "Dune"));
        Directory.CreateDirectory(Path.Combine(to, "Dune"));

        Assert.False(await _mover.MoveAsync("m", "Dune", from, to, CancellationToken.None));
        Assert.True(Directory.Exists(Path.Combine(from, "Dune")));
    }
}
