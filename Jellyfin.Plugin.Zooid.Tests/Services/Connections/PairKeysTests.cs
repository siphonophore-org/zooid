using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// Pair keys must be the same on both sides and differ by use.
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
            PairKeys.Derive(Secret, "aaaa", "bbbb", PairKeys.Requests),
            PairKeys.Derive(Secret, "bbbb", "aaaa", PairKeys.Requests));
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
            PairKeys.Derive(Secret, "aaaa", "bbbb", PairKeys.Requests),
            PairKeys.Derive(Secret, "aaaa", "bbbb", "other"));
    }
}
