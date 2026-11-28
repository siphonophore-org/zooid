using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A file permit holds only for the source that signed it, the connection and file it names, and its hour.
/// </summary>
public sealed class FilePermitTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A permit checks out for exactly what it was made for, and is safe to put in a URL.
    /// True: a holder can trust a permit sent in the signed query.
    /// False: a good permit would be refused, or broken by URL decoding.
    /// </summary>
    [Fact]
    public void Check_WhatItWasMadeFor_Passes()
    {
        var source = TestIdentity.Create().Get();
        var id = PublicIdentity.Of(source);

        var permit = FilePermit.Make(source, "caller", "5-abc", Now);

        Assert.True(FilePermit.Check(permit, id.ServerId, id.SigningPublicKey, "caller", "5-abc", Now));
        Assert.Equal(Uri.EscapeDataString(permit), permit);
    }

    /// <summary>
    /// Another caller, another file, another signer, a changed time, or a permit past its hour is refused.
    /// True: a permit cannot be passed on, reused for another file, forged, or stretched.
    /// False: one permit would open every file a holder keeps.
    /// </summary>
    [Fact]
    public void Check_AnythingElse_Fails()
    {
        var source = TestIdentity.Create().Get();
        var id = PublicIdentity.Of(source);
        var other = PublicIdentity.Of(TestIdentity.Create().Get());
        var permit = FilePermit.Make(source, "caller", "5-abc", Now);
        var stretched = (Now + FilePermit.Lifetime).AddHours(1).ToUnixTimeSeconds() + permit[permit.IndexOf('.', StringComparison.Ordinal)..];

        Assert.False(FilePermit.Check(permit, id.ServerId, id.SigningPublicKey, "someone", "5-abc", Now));
        Assert.False(FilePermit.Check(permit, id.ServerId, id.SigningPublicKey, "caller", "6-abc", Now));
        Assert.False(FilePermit.Check(permit, other.ServerId, other.SigningPublicKey, "caller", "5-abc", Now));
        Assert.False(FilePermit.Check(stretched, id.ServerId, id.SigningPublicKey, "caller", "5-abc", Now));
        Assert.False(FilePermit.Check(permit, id.ServerId, id.SigningPublicKey, "caller", "5-abc", Now + FilePermit.Lifetime));
        Assert.False(FilePermit.Check(null, id.ServerId, id.SigningPublicKey, "caller", "5-abc", Now));
        Assert.False(FilePermit.Check("junk", id.ServerId, id.SigningPublicKey, "caller", "5-abc", Now));
    }
}
