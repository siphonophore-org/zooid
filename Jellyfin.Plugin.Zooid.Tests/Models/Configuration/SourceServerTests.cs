using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Configuration;

/// <summary>
/// A server entry must connect only with an accepted identity and a URL, keep its mode through a save, and read its link speeds.
/// </summary>
public class SourceServerTests
{
    private static SourceServer Connected(ServerMode mode = ServerMode.Pull) => new()
    {
        Name = "peer",
        Url = "http://peer:8096",
        Identity = new ConnectionIdentity { ServerId = "peer-id", Accepted = true },
        Mode = mode
    };

    /// <summary>
    /// An entry is set up once its identity is accepted and it has a URL, and not before.
    /// True: a server is called only after both sides agreed to connect.
    /// False: an entry with no accepted identity would be scanned or sent hints.
    /// </summary>
    /// <param name="url">The entry's URL.</param>
    /// <param name="accepted">Whether its identity is accepted, or null for none.</param>
    /// <param name="configured">Whether the entry is set up.</param>
    [Theory]
    [InlineData("http://peer:8096", true, true)]
    [InlineData("http://peer:8096", false, false)]
    [InlineData("http://peer:8096", null, false)]
    [InlineData("", true, false)]
    public void IsConfigured_NeedsAnAcceptedIdentityAndAUrl(string url, bool? accepted, bool configured)
    {
        var server = new SourceServer { Url = url, Identity = accepted is { } yes ? new ConnectionIdentity { ServerId = "peer-id", Accepted = yes } : null };

        Assert.Equal(configured, server.IsConfigured);
    }

    /// <summary>
    /// A connection is known by the other server's ID from its identity.
    /// True: every lookup by a server's ID finds the entry the two servers agreed on.
    /// False: an entry with no identity could be found under an empty ID.
    /// </summary>
    [Fact]
    public void PeerId_ComesFromTheIdentity()
    {
        Assert.Equal("peer-id", Connected().PeerId);
        Assert.Equal(string.Empty, new SourceServer().PeerId);
    }

    /// <summary>
    /// A save keeps an entry's Push and Sync modes.
    /// True: sending changes stays on after a save.
    /// False: saving settings would quietly turn Sync or Push entries into Pull.
    /// </summary>
    [Fact]
    public void Sanitize_KeepsPushAndSync()
    {
        var server = Connected(ServerMode.Sync);
        Assert.True(server.Pushes);
        Assert.True(server.Pulls);

        var config = new PluginConfiguration { Servers = new List<SourceServer> { server, Connected(ServerMode.Push) } };
        config.SanitizeValues();

        Assert.Equal(ServerMode.Sync, config.Servers[0].Mode);
        Assert.Equal(ServerMode.Push, config.Servers[1].Mode);
    }

    /// <summary>
    /// A server entry's link stream speed is in megabits, and the scheduled speed takes over inside the
    /// bandwidth schedule's hours.
    /// True: the source sends at the rate the administrator set for the hour it is.
    /// False: the wrong rate, or none, would apply.
    /// </summary>
    [Fact]
    public void GetLinkStreamSpeedBytes_FollowsTheSchedule()
    {
        var server = new SourceServer { LinkStreamSpeedMbps = 80, LinkScheduledStreamSpeedMbps = 8 };
        var config = new PluginConfiguration { EnableBandwidthScheduling = true, ScheduledStartHour = 18, ScheduledEndHour = 23 };

        Assert.Equal(10_000_000, server.GetLinkStreamSpeedBytes(config.IsInBandwidthSchedule(12)));
        Assert.Equal(1_000_000, server.GetLinkStreamSpeedBytes(config.IsInBandwidthSchedule(20)));

        config.EnableBandwidthScheduling = false;
        Assert.Equal(10_000_000, server.GetLinkStreamSpeedBytes(config.IsInBandwidthSchedule(20)));
        Assert.Equal(0, new SourceServer().GetLinkStreamSpeedBytes(false));
    }
}
