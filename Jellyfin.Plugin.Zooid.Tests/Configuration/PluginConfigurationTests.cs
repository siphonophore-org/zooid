using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Configuration;

/// <summary>
/// SanitizeValues runs inside every configuration save, including the
/// settings page's, so it must never throw, and the XML surface must
/// round-trip every element without silently resetting user choices.
/// </summary>
public class PluginConfigurationTests
{
    /// <summary>
    /// Hostile or malformed paths (embedded NUL, the classic
    /// Path.GetFullPath thrower) must be dropped, not crash the save with a
    /// 500 the admin can't diagnose.
    /// </summary>
    [Fact]
    public void SanitizeValues_MalformedPaths_DroppedNotThrown()
    {
        var config = new PluginConfiguration
        {
            TempDownloadPath = "/tmp/ok\0bad",
            RecyclingBinPath = "/tmp/also\0bad"
        };
        var server = new SourceServer { Url = "http://source:8096", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "aaaabbbbccccddddeeeeffffgggghhhh", Accepted = true } };
        server.LibraryMappings.Add(new LibraryMapping
        {
            IsEnabled = true,
            SourceLibraryId = "s",
            LocalLibraryId = "l",
            LocalRootPath = "/media\0evil"
        });
        config.Servers.Add(server);

        var exception = Xunit.Record.Exception(() => config.SanitizeValues());

        Assert.Null(exception);
        Assert.True(string.IsNullOrEmpty(config.TempDownloadPath));
        Assert.True(string.IsNullOrEmpty(config.RecyclingBinPath));
        Assert.Equal(string.Empty, config.Servers[0].LibraryMappings[0].LocalRootPath);
    }

    /// <summary>
    /// Valid paths still normalize (traversal sequences resolved), the
    /// robustness fix must not disable the normalization it wraps.
    /// </summary>
    [Fact]
    public void SanitizeValues_ValidPaths_StillNormalized()
    {
        var config = new PluginConfiguration
        {
            TempDownloadPath = Path.Combine(Path.GetTempPath(), "a", "..", "b")
        };

        config.SanitizeValues();

        Assert.DoesNotContain("..", config.TempDownloadPath);
        Assert.EndsWith("b", config.TempDownloadPath!);
    }

    /// <summary>
    /// A bandwidth schedule ending at midnight is a real configuration. The
    /// sanitizer must keep hour 0 rather than treating it as unset.
    /// </summary>
    [Fact]
    public void SanitizeValues_MidnightEndHour_Preserved()
    {
        var config = new PluginConfiguration
        {
            ScheduledStartHour = 22,
            ScheduledEndHour = 0
        };

        config.SanitizeValues();

        Assert.Equal(0, config.ScheduledEndHour);
    }

    /// <summary>
    /// Equal start and end hours mean the scheduled speed applies all day.
    /// True: the schedule the user configured actually takes effect.
    /// False: the same-day comparison reduces to "hour >= X && hour &lt. X",
    /// which is never true, so the window silently never applies.
    /// </summary>
    [Fact]
    public void GetEffectiveDownloadSpeedBytes_EqualStartAndEndHour_UsesScheduledSpeed()
    {
        var config = new PluginConfiguration
        {
            EnableBandwidthScheduling = true,
            ScheduledStartHour = 3,
            ScheduledEndHour = 3,
            ScheduledDownloadSpeed = 5,
            MaxDownloadSpeed = 50
        };

        Assert.Equal(5L * 125_000, config.GetEffectiveDownloadSpeedBytes());
    }

    /// <summary>
    /// A window applies inside its hours and not outside them, including one that wraps past midnight.
    /// True: the scheduled speed is used exactly in its window, whatever hour the test runs at.
    /// False: the unscheduled speed would never be used, or a wrapping window would be ignored.
    /// </summary>
    [Theory]
    [InlineData(9, 17, 8, false)]
    [InlineData(9, 17, 9, true)]
    [InlineData(9, 17, 16, true)]
    [InlineData(9, 17, 17, false)]
    [InlineData(22, 6, 23, true)]
    [InlineData(22, 6, 3, true)]
    [InlineData(22, 6, 6, false)]
    [InlineData(22, 6, 12, false)]
    public void GetEffectiveDownloadSpeedBytes_UsesTheWindowAtThatHour(int start, int end, int hour, bool scheduled)
    {
        var config = new PluginConfiguration
        {
            EnableBandwidthScheduling = true,
            ScheduledStartHour = start,
            ScheduledEndHour = end,
            ScheduledDownloadSpeed = 5,
            MaxDownloadSpeed = 50
        };

        Assert.Equal((scheduled ? 5L : 50L) * 125_000, config.GetEffectiveDownloadSpeedBytes(hour));
    }

    /// <summary>
    /// Collection whitelist entries carry Type="BoxSet". The marker decides
    /// whether the Sync collections task mirrors them, so it must survive the
    /// XML round-trip, and an entry without a type must deserialize with a
    /// null Type, not fail.
    /// </summary>
    [Fact]
    public void FilteredItemType_RoundTripsAndToleratesAMissingType()
    {
        var config = new PluginConfiguration();
        var server = new SourceServer { Url = "http://source:8096", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "aaaabbbbccccddddeeeeffffgggghhhh", Accepted = true } };
        config.Servers.Add(server);
        server.LibraryMappings.Add(new LibraryMapping
        {
            IsEnabled = true,
            SourceLibraryId = "s",
            LocalLibraryId = "l",
            FilterMode = LibraryFilterMode.Whitelist,
            FilteredItems = new System.Collections.Generic.List<FilteredItem>
            {
                new() { ItemId = "abc", Name = "Favorites", Type = "BoxSet" },
                new() { ItemId = "ghi", Name = "Road Trip Mix", Type = "Playlist" },
                new() { ItemId = "def", Name = "Some Movie" }
            }
        });

        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var writer = new StringWriter();
        serializer.Serialize(writer, config);
        using var reader = new StringReader(writer.ToString());
        var roundTripped = (PluginConfiguration)serializer.Deserialize(reader)!;

        var items = roundTripped.Servers[0].LibraryMappings[0].FilteredItems!;
        Assert.Equal("BoxSet", items[0].Type);
        Assert.Equal("Playlist", items[1].Type);
        Assert.Null(items[2].Type);
    }

    /// <summary>
    /// A saved server entry with no identity is dropped, and one with an identity stays.
    /// True: only connections made by a join or an introduction stay in the config.
    /// False: an entry that is not a connection would linger with no way to reach it.
    /// </summary>
    [Fact]
    public void SanitizeValues_EntryWithoutIdentity_Dropped()
    {
        var config = new PluginConfiguration();
        config.Servers.Add(new SourceServer { Key = "bare", Url = "http://bare:8096" });
        config.Servers.Add(new SourceServer { Key = "new", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "aaaabbbbccccddddeeeeffffgggghhhh", Accepted = true } });

        config.SanitizeValues();

        Assert.Equal("new", Assert.Single(config.Servers).Key);
    }

    /// <summary>
    /// A server list that holds a null entry is repaired, and each server's stream limits are clamped.
    /// True: a hand edited settings file never stops the plugin from loading.
    /// False: the first save or load would throw and the settings could not be read.
    /// </summary>
    [Fact]
    public void SanitizeValues_NullServerEntry_IsDroppedAndLimitsClamped()
    {
        var config = new PluginConfiguration();
        config.Servers.Add(null!);
        config.Servers.Add(new SourceServer { Name = "a", LinkTakeMaxStreams = 5000, LinkMaxStreams = -3, Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "aaaabbbbccccddddeeeeffffgggghhhh", Accepted = true } });

        var exception = Xunit.Record.Exception(() => config.SanitizeValues());

        Assert.Null(exception);
        var server = Assert.Single(config.Servers);
        Assert.Equal(1000, server.LinkTakeMaxStreams);
        Assert.Equal(0, server.LinkMaxStreams);
    }

    /// <summary>
    /// A connection that takes the default is offered exactly the default libraries on each save, and one with its own list keeps it.
    /// True: changing the default offers every connection that takes it the new list, and an override stays as set.
    /// False: a connection set to the default would keep an old list, or an override would be overwritten.
    /// </summary>
    [Fact]
    public void SanitizeValues_DefaultOfferedLibraries_FollowToConnectionsThatTakeThem()
    {
        var config = new PluginConfiguration { DefaultOfferedLibraryIds = new() { "movies", "MOVIES", " ", "shows" } };
        config.Servers.Add(new SourceServer { Key = "d", OfferDefaultLibraries = true, OfferedLibraryIds = new() { "old" }, Identity = new ConnectionIdentity { ServerId = "d" } });
        config.Servers.Add(new SourceServer { Key = "o", OfferDefaultLibraries = false, OfferedLibraryIds = new() { "music" }, Identity = new ConnectionIdentity { ServerId = "o" } });

        config.SanitizeValues();

        Assert.Equal(new[] { "movies", "shows" }, config.DefaultOfferedLibraryIds);
        Assert.Equal(new[] { "movies", "shows" }, config.Servers[0].OfferedLibraryIds);
        Assert.Equal(new[] { "music" }, config.Servers[1].OfferedLibraryIds);
    }

    /// <summary>
    /// A mapping's source folders and left out folders are trimmed and kept once each, the first folder still taken becomes
    /// its main folder, and an empty list is dropped.
    /// True: a mapping always has a main folder that is one it takes, and a blank folder never matches every path.
    /// False: the main folder could point at a folder the mapping leaves out, or a blank entry would take the whole server.
    /// </summary>
    [Fact]
    public void SanitizeValues_SourceFolders_FirstTakenIsTheMainOne()
    {
        var config = new PluginConfiguration();
        var several = new LibraryMapping
        {
            SourceRootPath = "/old",
            SourceFolders = new() { " /src/b ", "", "/SRC/B", "/src/a", "/src/c" },
            ExcludedSourceFolders = new() { " /src/b", "/SRC/B", " " }
        };
        var none = new LibraryMapping { SourceRootPath = "/src/one", SourceFolders = new(), ExcludedSourceFolders = new() };
        config.Servers.Add(new SourceServer { Key = "s", Identity = new ConnectionIdentity { ServerId = "s" }, LibraryMappings = new() { several, none } });

        config.SanitizeValues();

        Assert.Equal(new[] { "/src/b", "/src/a", "/src/c" }, several.SourceFolders);
        Assert.Equal(new[] { "/src/b" }, several.ExcludedSourceFolders);
        Assert.Equal("/src/a", several.SourceRootPath);
        Assert.Null(none.SourceFolders);
        Assert.Null(none.ExcludedSourceFolders);
        Assert.Equal("/src/one", none.SourceRootPath);
    }

    /// <summary>
    /// The pool settings start off, hold to their ranges on save, and the marker is trimmed and never null.
    /// True: a pool share above 100 or holders past 5 can never be saved.
    /// False: a typed value out of range would size the pool past Cache size, or ask for more holders than can exist.
    /// </summary>
    [Fact]
    public void SanitizeValues_HoldsPoolSettingsToTheirRanges()
    {
        var fresh = new PluginConfiguration();
        Assert.Equal((0, 2, 0, 0, string.Empty), (fresh.PoolSharePercent, fresh.HoldersPerTitle, fresh.PoolFillSpeedMbps, fresh.MonthlyDataGb, fresh.PoolMarker));

        var config = new PluginConfiguration { PoolSharePercent = 150, HoldersPerTitle = 9, PoolFillSpeedMbps = -1, MonthlyDataGb = -5, PoolMarker = null! };
        config.SanitizeValues();
        Assert.Equal((100, 5, 0, 0, string.Empty), (config.PoolSharePercent, config.HoldersPerTitle, config.PoolFillSpeedMbps, config.MonthlyDataGb, config.PoolMarker));

        config.HoldersPerTitle = 0;
        config.PoolMarker = "  m  ";
        config.SanitizeValues();
        Assert.Equal((1, "m"), (config.HoldersPerTitle, config.PoolMarker));
    }

    /// <summary>
    /// A server is a holder while it has a pool share and a link cache to share, whatever its role.
    /// True: a Server with a pool share holds titles for its connections, and one with no cache holds none.
    /// False: only depots could hold, or a pool would run with no Cache size to share.
    /// </summary>
    [Theory]
    [InlineData(10, LinkCacheSizing.Fixed, ServerRole.Server, true)]
    [InlineData(10, LinkCacheSizing.All, ServerRole.Depot, true)]
    [InlineData(0, LinkCacheSizing.Fixed, ServerRole.Depot, false)]
    [InlineData(10, LinkCacheSizing.Off, ServerRole.Depot, false)]
    public void IsHolder_NeedsAShareAndALinkCache(int share, LinkCacheSizing sizing, ServerRole role, bool holder)
    {
        var config = new PluginConfiguration { PoolSharePercent = share, LinkCacheSizing = sizing, LinkCacheSizeGb = 1, Role = role };

        Assert.Equal(holder, config.IsHolder);
    }

    /// <summary>
    /// The pool fill speed is the lower of Pool fill speed and the download speed for the hour, either alone when the other is no limit.
    /// True: a fill keeps to both limits and to the download schedule.
    /// False: a fill would ignore the download speed, or its own limit.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0L)]
    [InlineData(8, 0, 1_000_000L)]
    [InlineData(0, 16, 2_000_000L)]
    [InlineData(8, 16, 1_000_000L)]
    [InlineData(80, 16, 2_000_000L)]
    public void GetPoolFillSpeedBytes_TakesTheLowerLimit(int pool, int download, long expected)
    {
        var config = new PluginConfiguration { PoolFillSpeedMbps = pool, MaxDownloadSpeed = download };

        Assert.Equal(expected, config.GetPoolFillSpeedBytes(12));
    }

    /// <summary>
    /// Inside the bandwidth schedule the scheduled download speed caps a pool fill.
    /// True: an overnight schedule holds pool fills too.
    /// False: a fill would run at the daytime speed through the scheduled hours.
    /// </summary>
    [Fact]
    public void GetPoolFillSpeedBytes_FollowsTheSchedule()
    {
        var config = new PluginConfiguration { PoolFillSpeedMbps = 80, MaxDownloadSpeed = 0, EnableBandwidthScheduling = true, ScheduledStartHour = 0, ScheduledEndHour = 6, ScheduledDownloadSpeed = 8 };

        Assert.Equal(1_000_000L, config.GetPoolFillSpeedBytes(3));
        Assert.Equal(10_000_000L, config.GetPoolFillSpeedBytes(12));
    }

    /// <summary>
    /// The conversion settings are out of range, as a hand edited file can have them.
    /// True: each is brought into its range, and converting is off until chosen.
    /// False: a source would convert for others without being told to, or ask for an impossible format.
    /// </summary>
    [Fact]
    public void SanitizeValues_Conversion_IsClampedAndOffByDefault()
    {
        var config = new PluginConfiguration { ConvertedStorageGb = 0, ConversionMaxChannels = 99, ConversionMaxBitrateMbps = -1, ConversionMaxHeight = 50, ConversionMusicBitrateKbps = 9 };
        config.SanitizeValues();

        Assert.Equal((1, 8, 0, 240, 64), (config.ConvertedStorageGb, config.ConversionMaxChannels, config.ConversionMaxBitrateMbps, config.ConversionMaxHeight, config.ConversionMusicBitrateKbps));
        Assert.False(config.ConvertDownloads);
        Assert.Null(Jellyfin.Plugin.Zooid.Services.Conversion.ConversionProfiles.WishOf(new PluginConfiguration()));
    }
}
