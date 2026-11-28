using System;
using System.Text;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// Identity keys must sign and agree on secrets so two servers trust each other without sending a key.
/// </summary>
public class IdentityKeysTests
{
    /// <summary>
    /// A new identity holds every key and a marker.
    /// True: a fresh install can connect at once.
    /// False: a half made identity would fail every call.
    /// </summary>
    [Fact]
    public void Create_HoldsEveryKey()
    {
        var identity = IdentityKeys.Create(DateTime.UtcNow);

        Assert.True(identity.IsComplete);
    }

    /// <summary>
    /// A signature checks against its own key and fails on changed data.
    /// True: signed tickets cannot be altered.
    /// False: an introducer could change a ticket.
    /// </summary>
    [Fact]
    public void SignVerify_RoundTripsAndCatchesChanges()
    {
        var identity = IdentityKeys.Create(DateTime.UtcNow);
        var data = Encoding.UTF8.GetBytes("hello");

        var signature = IdentityKeys.Sign(identity, data);

        Assert.True(IdentityKeys.Verify(identity.SigningPublicKey, data, signature));
        Assert.False(IdentityKeys.Verify(identity.SigningPublicKey, Encoding.UTF8.GetBytes("hellO"), signature));
    }

    /// <summary>
    /// A signature from one key fails against another, and junk fails without throwing.
    /// True: only the key holder can sign.
    /// False: any key would pass, or a bad header would crash.
    /// </summary>
    [Fact]
    public void Verify_OtherKeyOrJunk_False()
    {
        var a = IdentityKeys.Create(DateTime.UtcNow);
        var b = IdentityKeys.Create(DateTime.UtcNow);
        var data = Encoding.UTF8.GetBytes("x");

        Assert.False(IdentityKeys.Verify(b.SigningPublicKey, data, IdentityKeys.Sign(a, data)));
        Assert.False(IdentityKeys.Verify("bad", data, "bad"));
    }

    /// <summary>
    /// Both sides of a pair work out the same secret.
    /// True: a connection's keys need never be sent.
    /// False: the two servers could not sign for each other.
    /// </summary>
    [Fact]
    public void SharedSecret_BothSidesAgree()
    {
        var a = IdentityKeys.Create(DateTime.UtcNow);
        var b = IdentityKeys.Create(DateTime.UtcNow);

        var ab = IdentityKeys.SharedSecret(a, b.ExchangePublicKey);
        var ba = IdentityKeys.SharedSecret(b, a.ExchangePublicKey);

        Assert.NotNull(ab);
        Assert.Equal(ab, ba);
    }

    /// <summary>
    /// A third server gets a different secret with either side.
    /// True: a server that left knows only its own pair secrets.
    /// False: one member could read every other pair.
    /// </summary>
    [Fact]
    public void SharedSecret_ThirdServerDiffers()
    {
        var a = IdentityKeys.Create(DateTime.UtcNow);
        var b = IdentityKeys.Create(DateTime.UtcNow);
        var c = IdentityKeys.Create(DateTime.UtcNow);

        Assert.NotEqual(IdentityKeys.SharedSecret(a, b.ExchangePublicKey), IdentityKeys.SharedSecret(c, b.ExchangePublicKey));
    }

    /// <summary>
    /// A bad public key gives no secret.
    /// True: junk is refused cleanly.
    /// False: a bad key could crash a join.
    /// </summary>
    [Fact]
    public void SharedSecret_BadKey_Null()
    {
        var a = IdentityKeys.Create(DateTime.UtcNow);

        Assert.Null(IdentityKeys.SharedSecret(a, "not a key"));
        Assert.Null(IdentityKeys.SharedSecret(a, null));
    }
}
