using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A vouch holds only for the source that signed it, the server it is about, and its hour.
/// </summary>
public sealed class ConnectionVouchTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A vouch checks out for the source and server it was made for until its hour ends, and is safe to put in a URL.
    /// True: a holder can trust a vouch the caller shows it.
    /// False: a good vouch would be refused, and holders would leave out every source's titles.
    /// </summary>
    [Fact]
    public void Check_WhatItWasMadeFor_Passes()
    {
        var source = TestIdentity.Create().Get();
        var id = PublicIdentity.Of(source);

        var vouch = ConnectionVouch.Make(source, "caller", Now);

        Assert.True(ConnectionVouch.Check(vouch, id.ServerId, id.SigningPublicKey, "caller", Now));
        Assert.True(ConnectionVouch.Check(vouch, id.ServerId, id.SigningPublicKey, "caller", Now + ConnectionVouch.Lifetime - TimeSpan.FromSeconds(1)));
        Assert.Equal(Now + ConnectionVouch.Lifetime, ConnectionVouch.ExpiresOf(vouch));
        Assert.Equal(Uri.EscapeDataString(vouch), vouch);
    }

    /// <summary>
    /// A vouch from a source whose clock runs ahead still holds, up to one lifetime ahead.
    /// True: servers with a small clock gap still trust each other's vouches.
    /// False: a source a few minutes fast would have its titles left out.
    /// </summary>
    [Fact]
    public void Check_SourceClockAhead_Passes()
    {
        var source = TestIdentity.Create().Get();
        var id = PublicIdentity.Of(source);

        var vouch = ConnectionVouch.Make(source, "caller", Now + TimeSpan.FromMinutes(5));

        Assert.True(ConnectionVouch.Check(vouch, id.ServerId, id.SigningPublicKey, "caller", Now));
    }

    /// <summary>
    /// A vouch signed by another server is refused.
    /// True: only the source itself can say who its connections are.
    /// False: any server could vouch in a source's name.
    /// </summary>
    [Fact]
    public void Check_WrongSigner_Fails()
    {
        var source = PublicIdentity.Of(TestIdentity.Create().Get());
        var other = TestIdentity.Create().Get();

        var vouch = ConnectionVouch.Make(other, "caller", Now);

        Assert.False(ConnectionVouch.Check(vouch, source.ServerId, source.SigningPublicKey, "caller", Now));
        Assert.False(ConnectionVouch.Check(vouch, source.ServerId, PublicIdentity.Of(other).SigningPublicKey, "caller", Now));
    }

    /// <summary>
    /// A vouch about one server is refused when another server shows it.
    /// True: a vouch cannot be passed on to a server the source does not know.
    /// False: one connection could hand its vouches to anyone.
    /// </summary>
    [Fact]
    public void Check_OtherSubject_Fails()
    {
        var source = TestIdentity.Create().Get();
        var id = PublicIdentity.Of(source);

        var vouch = ConnectionVouch.Make(source, "caller", Now);

        Assert.False(ConnectionVouch.Check(vouch, id.ServerId, id.SigningPublicKey, "someone", Now));
    }

    /// <summary>
    /// A vouch past its hour, one whose end was changed, or one that is not a vouch is refused.
    /// True: a server the source turned off loses its vouch within the hour, and no vouch can be stretched.
    /// False: an old vouch would hold forever after a disconnect.
    /// </summary>
    [Fact]
    public void Check_ExpiredOrChanged_Fails()
    {
        var source = TestIdentity.Create().Get();
        var id = PublicIdentity.Of(source);
        var vouch = ConnectionVouch.Make(source, "caller", Now);
        var stretched = (Now + ConnectionVouch.Lifetime).AddMinutes(1).ToUnixTimeSeconds() + vouch[vouch.IndexOf('.', StringComparison.Ordinal)..];
        var far = ConnectionVouch.Make(source, "caller", Now + ConnectionVouch.Lifetime + TimeSpan.FromMinutes(1));

        Assert.False(ConnectionVouch.Check(vouch, id.ServerId, id.SigningPublicKey, "caller", Now + ConnectionVouch.Lifetime));
        Assert.False(ConnectionVouch.Check(stretched, id.ServerId, id.SigningPublicKey, "caller", Now));
        Assert.False(ConnectionVouch.Check(far, id.ServerId, id.SigningPublicKey, "caller", Now));
        Assert.False(ConnectionVouch.Check(null, id.ServerId, id.SigningPublicKey, "caller", Now));
        Assert.False(ConnectionVouch.Check("junk", id.ServerId, id.SigningPublicKey, "caller", Now));
        Assert.False(ConnectionVouch.Check(vouch, id.ServerId, null, "caller", Now));
    }

    /// <summary>
    /// The end of a vouch is read from its text, and text that is not a vouch has none.
    /// True: a caller knows when to ask a source again.
    /// False: a caller would ask every time, or keep a vouch past its end.
    /// </summary>
    /// <param name="text">The text read.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("junk")]
    [InlineData(".abc")]
    [InlineData("123.")]
    [InlineData("-5.abc")]
    [InlineData("99999999999999999.abc")]
    public void ExpiresOf_NotAVouch_IsNull(string? text)
    {
        Assert.Null(ConnectionVouch.ExpiresOf(text));
    }
}
