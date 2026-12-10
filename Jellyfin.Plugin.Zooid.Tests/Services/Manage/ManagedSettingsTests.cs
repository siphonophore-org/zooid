using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Jellyfin.Plugin.Zooid.Services.Manage;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Manage;

/// <summary>
/// A manager's edits must land on a copy of the settings, only on what a manager may change, and never shut the manager out.
/// </summary>
public sealed class ManagedSettingsTests
{
    private const string ManagerId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OtherId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string ThirdId = "cccccccccccccccccccccccccccccccc";
    private const string Movies = "11111111111111111111111111111111";
    private const string Shows = "22222222222222222222222222222222";
    private const string User = "33333333333333333333333333333333";

    private static PluginConfiguration Config()
    {
        var config = new PluginConfiguration { DefaultOfferedLibraryIds = { Movies } };
        config.Servers.Add(Server("manager", ManagerId));
        config.Servers.Add(Server("other", OtherId));
        config.Servers.Add(Server("third", ThirdId));
        config.Servers[0].AddressLock.Add("203.0.113.0/24");
        config.Servers[1].LibraryMappings.Add(new LibraryMapping { SourceLibraryId = "theirs", LocalLibraryId = Movies });
        return config;
    }

    private static SourceServer Server(string key, string id)
        => new() { Key = key, Name = key, Url = "http://" + key + ":8096", Identity = new ConnectionIdentity { ServerId = id, Accepted = true } };

    private static ManagedConnectionEdit Edit(Action<ManagedConnectionEdit>? change = null)
    {
        var edit = new ManagedConnectionEdit { Name = "Renamed", Mode = ServerMode.Sync, Url = "http://renamed:8096", Rank = 2 };
        change?.Invoke(edit);
        return edit;
    }

    private static PluginConfiguration? Apply(PluginConfiguration config, string serverId, ManagedConnectionEdit edit)
        => ManagedSettings.WithConnection(config, serverId, edit, ManagerId, new Dictionary<string, IReadOnlyList<string>> { [Movies] = new[] { "/media/movies" }, [Shows] = new[] { "/media/shows" } }, new HashSet<string> { User });

    /// <summary>
    /// Cache settings read and written back give the same settings, on a copy.
    /// True: the manager sees and saves the cache settings as they are.
    /// False: a save would change a setting the manager never touched, or change the live settings before the save.
    /// </summary>
    [Fact]
    public void WithCache_RoundTripsOnACopy()
    {
        var config = Config();
        config.LinkCacheSizing = LinkCacheSizing.Fixed;
        config.LinkCacheSizeGb = 4000;
        config.PoolSharePercent = 80;
        config.PoolFilesPerRun = 7;
        var cache = ManagedSettings.CacheOf(config);
        cache.PoolGbPerRun = 55;

        var copy = ManagedSettings.WithCache(config, cache);

        Assert.NotSame(config, copy);
        Assert.Equal((LinkCacheSizing.Fixed, 4000, 80, 7, 55), (copy.LinkCacheSizing, copy.LinkCacheSizeGb, copy.PoolSharePercent, copy.PoolFilesPerRun, copy.PoolGbPerRun));
        Assert.Equal(100, config.PoolGbPerRun);
        Assert.Equal(3, copy.Servers.Count);
    }

    /// <summary>
    /// An edit of a connection writes its fields and moves it to its rank, on a copy.
    /// True: the manager changes a connection there as the editor does here.
    /// False: the edit would be lost, or the connection would land in the wrong place.
    /// </summary>
    [Fact]
    public void WithConnection_WritesTheFieldsAndRank()
    {
        var config = Config();

        var copy = Apply(config, ThirdId, Edit(e => { e.AllowLinking = true; e.LinkCompatibility = true; }))!;

        var third = copy.Servers.Single(s => s.PeerId == ThirdId);
        Assert.Equal(("Renamed", ServerMode.Sync, "http://renamed:8096"), (third.Name, third.Mode, third.Url));
        Assert.Equal((true, true), (third.AllowLinking, third.LinkCompatibility));
        Assert.Equal(new[] { ManagerId, ThirdId, OtherId }, copy.Servers.Select(s => s.PeerId));
        Assert.Equal("third", config.Servers[2].Name);
    }

    /// <summary>
    /// A connection that is not here gives nothing to save.
    /// True: the manager hears that the connection is gone.
    /// False: the edit would be written to another connection or throw.
    /// </summary>
    [Fact]
    public void WithConnection_NoSuchConnection_IsNull()
    {
        Assert.Null(Apply(Config(), "dddddddddddddddddddddddddddddddd", Edit()));
    }

    /// <summary>
    /// The manager's own connection stays on and keeps its address lock, whatever the edit says.
    /// True: no edit can shut the manager out of the server it manages.
    /// False: one save could leave the server with no way to be managed except by hand.
    /// </summary>
    [Fact]
    public void WithConnection_ManagersOwnEntry_StaysReachable()
    {
        var copy = Apply(Config(), ManagerId, Edit(e => { e.IsEnabled = false; e.AddressLock = new List<string> { "198.51.100.1" }; }))!;

        var manager = copy.Servers.Single(s => s.PeerId == ManagerId);
        Assert.True(manager.IsEnabled);
        Assert.Equal(new[] { "203.0.113.0/24" }, manager.AddressLock);
    }

    /// <summary>
    /// Offered libraries and a Plays as user the server does not have are dropped, and the default list is taken when asked.
    /// True: the manager can only offer what is there, and pick a user who is there.
    /// False: a connection would be offered a library ID that names nothing, or play as a user who is not there.
    /// </summary>
    [Fact]
    public void WithConnection_UnknownLibrariesAndUsers_AreDropped()
    {
        var own = Apply(Config(), OtherId, Edit(e => { e.OfferedLibraryIds = new List<string> { Shows, "ffffffffffffffffffffffffffffffff" }; e.PlaysAsUserId = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"; }))!;
        var byDefault = Apply(Config(), OtherId, Edit(e => { e.OfferDefaultLibraries = true; e.PlaysAsUserId = User; }))!;

        var other = own.Servers.Single(s => s.PeerId == OtherId);
        Assert.Equal(new[] { Shows }, other.OfferedLibraryIds);
        Assert.Empty(other.PlaysAsUserId);
        var defaulted = byDefault.Servers.Single(s => s.PeerId == OtherId);
        Assert.Equal(new[] { Movies }, defaulted.OfferedLibraryIds);
        Assert.Equal(User, defaulted.PlaysAsUserId);
    }

    /// <summary>
    /// A mapping whose local folders leave its library's folders is dropped, a split folder included.
    /// True: a manager can only have files written inside this server's own library folders.
    /// False: a manager could have this server write files anywhere, such as its plugins folder, and run code there.
    /// </summary>
    /// <param name="root">The mapping's main local folder.</param>
    /// <param name="split">A split folder, or null for none.</param>
    /// <param name="kept">Whether the mapping is kept.</param>
    [Theory]
    [InlineData("/media/movies", null, true)]
    [InlineData("/media/movies/4k", "/media/movies/hd", true)]
    [InlineData("/config/plugins", null, false)]
    [InlineData("/media/movies/../../config/plugins", null, false)]
    [InlineData("/media/movies", "/etc", false)]
    [InlineData("/media/shows", null, false)]
    public void WithConnection_MappingOutsideItsLibrary_IsDropped(string root, string? split, bool kept)
    {
        var mapping = new LibraryMapping { SourceLibraryId = "a", LocalLibraryId = Movies, LocalRootPath = root, SplitRootPaths = split is null ? null : new List<string> { split } };

        var copy = Apply(Config(), OtherId, Edit(e => e.LibraryMappings = new List<LibraryMapping> { mapping }))!;

        Assert.Equal(kept ? 1 : 0, copy.Servers.Single(s => s.PeerId == OtherId).LibraryMappings.Count);
    }

    /// <summary>
    /// No mappings in the edit keeps the ones the connection has, and a mapping to a library that is not here is dropped.
    /// True: an editor whose other server did not answer keeps the mappings, and a mapping always names a library here.
    /// False: a slow server would wipe a connection's mappings, or a mapping would point at nothing.
    /// </summary>
    [Fact]
    public void WithConnection_Mappings_KeptOrChecked()
    {
        var kept = Apply(Config(), OtherId, Edit())!;
        var checkedMappings = Apply(Config(), OtherId, Edit(e => e.LibraryMappings = new List<LibraryMapping>
        {
            new() { SourceLibraryId = "a", LocalLibraryId = Shows, LocalRootPath = "/media/shows/anime", StorageMode = Jellyfin.Plugin.Zooid.Models.ContentSync.StorageMode.Link },
            new() { SourceLibraryId = "b", LocalLibraryId = "ffffffffffffffffffffffffffffffff" }
        }))!;

        Assert.Equal("theirs", Assert.Single(kept.Servers.Single(s => s.PeerId == OtherId).LibraryMappings).SourceLibraryId);
        var mapping = Assert.Single(checkedMappings.Servers.Single(s => s.PeerId == OtherId).LibraryMappings);
        Assert.Equal(("a", Jellyfin.Plugin.Zooid.Models.ContentSync.StorageMode.Link), (mapping.SourceLibraryId, mapping.StorageMode));
    }
}
