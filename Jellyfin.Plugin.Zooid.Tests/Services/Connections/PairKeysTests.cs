using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// Pair keys must be the same on both sides and differ by use and rekey counter.
/// </summary>
public class PairKeysTests
{
    private static readonly byte[] Secret = new byte[32];

    /// <summary>
    /// The order the IDs are given in does not change the key.
    /// True: both servers derive one key.
    /// False: each side would sign with a different key.
    /// </summary>
    [Fact]
    public void Derive_OrderOfIds_SameKey()
    {
        Assert.Equal(
            PairKeys.Derive(Secret, "aaaa", "bbbb", 0, PairKeys.Requests),
            PairKeys.Derive(Secret, "bbbb", "aaaa", 0, PairKeys.Requests));
    }

    /// <summary>
    /// A rekey gives a new key.
    /// True: resetting one connection retires its old key.
    /// False: a rekey would change nothing.
    /// </summary>
    [Fact]
    public void Derive_NewCounter_NewKey()
    {
        Assert.NotEqual(
            PairKeys.Derive(Secret, "aaaa", "bbbb", 0, PairKeys.Requests),
            PairKeys.Derive(Secret, "aaaa", "bbbb", 1, PairKeys.Requests));
    }

    /// <summary>
    /// Each use has its own key.
    /// True: an address proof cannot be replayed as a request.
    /// False: one key would serve two purposes.
    /// </summary>
    [Fact]
    public void Derive_OtherUse_OtherKey()
    {
        Assert.NotEqual(
            PairKeys.Derive(Secret, "aaaa", "bbbb", 0, PairKeys.Requests),
            PairKeys.Derive(Secret, "aaaa", "bbbb", 0, PairKeys.Prove));
    }

    /// <summary>
    /// A negative counter is refused.
    /// True: a corrupt counter is caught.
    /// False: a bad value would derive silently.
    /// </summary>
    [Fact]
    public void Derive_NegativeCounter_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PairKeys.Derive(Secret, "a", "b", -1, PairKeys.Requests));
    }
}
