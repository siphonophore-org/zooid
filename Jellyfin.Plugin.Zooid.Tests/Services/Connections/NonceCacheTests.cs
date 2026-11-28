using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The nonce cache must refuse a repeated request within its window.
/// </summary>
public class NonceCacheTests
{
    /// <summary>
    /// A nonce is accepted once and refused after.
    /// True: a captured request cannot be sent again.
    /// False: replays would pass.
    /// </summary>
    [Fact]
    public void TryUse_Repeat_Refused()
    {
        var cache = new NonceCache(new ManualTimeProvider());

        Assert.True(cache.TryUse("a", "n1"));
        Assert.False(cache.TryUse("a", "n1"));
    }

    /// <summary>
    /// Nonces are kept per sender.
    /// True: two servers never clash on a value.
    /// False: one server's nonce could block another's.
    /// </summary>
    [Fact]
    public void TryUse_OtherSender_Accepted()
    {
        var cache = new NonceCache(new ManualTimeProvider());

        Assert.True(cache.TryUse("a", "n1"));
        Assert.True(cache.TryUse("b", "n1"));
    }

    /// <summary>
    /// Once a sender has sent many nonces, the ones past their window are forgotten.
    /// True: memory stays bounded however long a connection runs.
    /// False: the cache would grow forever.
    /// </summary>
    [Fact]
    public void TryUse_ManyNonces_ForgetsThosePastTheWindow()
    {
        var clock = new ManualTimeProvider();
        var cache = new NonceCache(clock);
        cache.TryUse("a", "n1");
        clock.Advance(NonceCache.Window * 3);

        for (var i = 0; i <= 100_001; i++)
        {
            cache.TryUse("a", "m" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.True(cache.TryUse("a", "n1"));
        Assert.False(cache.TryUse("a", "m5"));
    }
}
