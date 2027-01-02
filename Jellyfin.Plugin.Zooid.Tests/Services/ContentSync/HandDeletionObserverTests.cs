using System.IO;
using Microsoft.Extensions.DependencyInjection;
using System;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// The observer must record copies a user deletes by hand, and never a removal Zooid made itself.
/// </summary>
public sealed class HandDeletionObserverTests : IDisposable
{
    private readonly DatabaseTempFolder _folder = new("hand-deletions");
    private readonly SyncDatabase _database;
    private readonly HandDeletionStore _store;
    private readonly HandDeletionObserver _observer;

    /// <summary>
    /// Initializes a new instance of the <see cref="HandDeletionObserverTests"/> class.
    /// </summary>
    public HandDeletionObserverTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        _store = new HandDeletionStore(new FixedProvider(_database), NullLogger<HandDeletionStore>.Instance);
        var config = new PluginConfiguration();
        config.Servers.Add(new SourceServer
        {
            Url = "https://a.test",
            Mode = ServerMode.Pull,
            Identity = new ConnectionIdentity { ServerId = "a", Accepted = true },
            LibraryMappings = { new LibraryMapping { SourceRootPath = "/src", LocalRootPath = "/nowhere-zooid/films", StorageMode = StorageMode.Copy } },
        });
        _observer = new HandDeletionObserver(InterfaceStub.Create<ILibraryManager>().Proxy, new FakeConfigManager(config), _store, NullLogger<HandDeletionObserver>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    /// <summary>
    /// A copy deleted by hand is recorded, here as its whole title since the folder is gone.
    /// True: no connection brings it back.
    /// False: deleted films would come back on the next scan.
    /// </summary>
    [Fact]
    public void Note_HandDeletedCopy_Recorded()
    {
        _observer.Note("/nowhere-zooid/films/Dune (2021)/Dune.mkv");

        Assert.True(HandDeletionStore.Contains(_store.All(), "/nowhere-zooid/films", "Dune (2021)/Other.mkv"));
    }

    /// <summary>
    /// A removal Zooid made is not recorded.
    /// True: an upgrade or a Removed files cleanup never blocks the title.
    /// False: Zooid's own removals would stop a title for good.
    /// </summary>
    [Fact]
    public void Note_ZooidRemoval_Ignored()
    {
        WrittenFiles.MarkRemoved("/nowhere-zooid/films/Arrival (2016)/Arrival.mkv");

        _observer.Note("/nowhere-zooid/films/Arrival (2016)/Arrival.mkv");

        Assert.False(HandDeletionStore.Contains(_store.All(), "/nowhere-zooid/films", "Arrival (2016)/Arrival.mkv"));
    }

    /// <summary>
    /// A copy Zooid wrote today and a user then deletes by hand is recorded.
    /// True: a film deleted soon after it arrived stays away.
    /// False: every film deleted within a day of its download comes back on the next sync.
    /// </summary>
    [Fact]
    public void Note_HandDeletedFreshCopy_Recorded()
    {
        WrittenFiles.Mark("/nowhere-zooid/films/Heat (1995)/Heat.mkv");

        _observer.Note("/nowhere-zooid/films/Heat (1995)/Heat.mkv");

        Assert.True(HandDeletionStore.Contains(_store.All(), "/nowhere-zooid/films", "Heat (1995)/Heat.mkv"));
    }

    /// <summary>
    /// A file outside every copy mapping is not recorded.
    /// True: files outside synced libraries are left alone.
    /// False: any deletion on the server would be recorded.
    /// </summary>
    [Fact]
    public void Note_OutsideMappings_Ignored()
    {
        _observer.Note("/elsewhere/Film/f.mkv");

        Assert.False(HandDeletionStore.Contains(_store.All(), "/elsewhere", "Film/f.mkv"));
    }

    /// <summary>
    /// The key is the path under the root with forward slashes.
    /// True: Windows and Unix paths compare equal.
    /// False: a deletion on Windows would never match.
    /// </summary>
    [Theory]
    [InlineData("/m", "/m/A/b.mkv", "A/b.mkv")]
    [InlineData("D:\\m", "D:\\m\\A\\b.mkv", "A/b.mkv")]
    [InlineData("/m", "/mx/A/b.mkv", null)]
    public void KeyOf_Shapes(string root, string path, string? expected)
    {
        Assert.Equal(expected, HandDeletionObserver.KeyOf(root, path));
    }

    /// <summary>
    /// A converted copy is deleted by hand.
    /// True: it is noted under its original's name, the one a source offers.
    /// False: the next scan would bring the title back.
    /// </summary>
    [Fact]
    public void Note_ConvertedCopy_IsNotedAsItsOriginal()
    {
        var root = _folder.DataPath;
        Directory.CreateDirectory(Path.Combine(root, "Dune"));
        var config = new PluginConfiguration();
        config.Servers.Add(new SourceServer
        {
            Url = "https://a.test",
            Mode = ServerMode.Pull,
            Identity = new ConnectionIdentity { ServerId = "a", Accepted = true },
            LibraryMappings = { new LibraryMapping { SourceRootPath = "/src", LocalRootPath = root, StorageMode = StorageMode.Copy } },
        });
        var table = new Jellyfin.Plugin.Zooid.Services.ContentSync.Tables.ContentSyncTableManager(new FixedProvider(_database), NullLogger<Jellyfin.Plugin.Zooid.Services.ContentSync.Tables.ContentSyncTableManager>.Instance);
        table.Upsert(new Jellyfin.Plugin.Zooid.Models.ContentSync.SyncItem { SourceItemId = "a", SourceLibraryId = "lib", LocalLibraryId = "here", SourcePath = "/src/Dune/Dune.mkv", LocalPath = Path.Combine(root, "Dune", "Dune.mp4"), SourceSize = 9, ConvertedSize = 4, ConvertedFrom = 9, StatusDate = DateTime.UtcNow, SourceCreateDate = DateTime.UtcNow });
        using var services = new ServiceCollection().AddSingleton(table).BuildServiceProvider();
        var observer = new HandDeletionObserver(InterfaceStub.Create<ILibraryManager>().Proxy, new FakeConfigManager(config), _store, NullLogger<HandDeletionObserver>.Instance, new Jellyfin.Plugin.Zooid.Services.Links.TableLinkRegistry(services));

        observer.Note(Path.Combine(root, "Dune", "Dune.mp4"));

        Assert.True(HandDeletionStore.Contains(_store.All(), root, "Dune/Dune.mkv"));
    }
}
