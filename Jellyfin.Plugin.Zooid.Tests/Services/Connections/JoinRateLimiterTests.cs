using System;
using System.Net;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The join limiter must slow a caller that guesses codes, whichever address it picks, and leave the others alone.
/// </summary>
public class JoinRateLimiterTests
{
    private readonly ManualTimeProvider _clock = new();

    /// <summary>
    /// A caller is refused past its limit and let in again once the window has passed.
    /// True: codes cannot be guessed at speed, and a mistyped code does not lock a caller out for good.
    /// False: a caller could guess without end, or never join again.
    /// </summary>
    [Fact]
    public void TryCall_PastTheLimit_IsRefusedUntilTheWindowPasses()
    {
        var limiter = new JoinRateLimiter(_clock);
        var caller = IPAddress.Parse("203.0.113.7");

        var allowed = Spend(limiter, caller);
        var over = limiter.TryCall(caller);
        _clock.Advance(JoinRateLimiter.Window + TimeSpan.FromSeconds(1));

        Assert.Equal(JoinRateLimiter.PerWindow, allowed);
        Assert.False(over);
        Assert.True(limiter.TryCall(caller));
    }

    /// <summary>
    /// Addresses of one IPv6 /64 network share a limit, and an IPv4 address counts the same however it arrives.
    /// True: a host cannot guess on by switching between the addresses it owns.
    /// False: one host has a fresh limit for each of its billions of addresses.
    /// </summary>
    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", false)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", true)]
    [InlineData("203.0.113.7", "::ffff:203.0.113.7", false)]
    [InlineData("203.0.113.7", "203.0.113.8", true)]
    public void TryCall_OtherAddress_SharesTheLimitOnlyWithinOneCaller(string first, string second, bool allowed)
    {
        var limiter = new JoinRateLimiter(_clock);
        Spend(limiter, IPAddress.Parse(first));

        Assert.Equal(allowed, limiter.TryCall(IPAddress.Parse(second)));
    }

    /// <summary>
    /// Calls from no known address share one limit.
    /// True: a caller whose address cannot be read is still limited.
    /// False: such a caller could guess without end.
    /// </summary>
    [Fact]
    public void TryCall_NoAddress_IsLimited()
    {
        var limiter = new JoinRateLimiter(_clock);

        Assert.Equal(JoinRateLimiter.PerWindow, Spend(limiter, null));
        Assert.False(limiter.TryCall(null));
    }

    private static int Spend(JoinRateLimiter limiter, IPAddress? caller)
    {
        var allowed = 0;
        for (var i = 0; i < JoinRateLimiter.PerWindow; i++)
        {
            allowed += limiter.TryCall(caller) ? 1 : 0;
        }

        return allowed;
    }
}
