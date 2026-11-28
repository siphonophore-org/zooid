using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A join code must round trip as pasted text and refuse anything malformed.
/// </summary>
public class JoinCodeTests
{
    private static JoinCode Sample() =>
        new("abcdefghijklmnopqrstuvwxyz234567", "https://jf.example.com", RequestSignature.NewNonce() + "xxxxxxxx", 2_000_000_000);

    /// <summary>
    /// A code reads back as it was written.
    /// True: pasting a code works.
    /// False: no join could start.
    /// </summary>
    [Fact]
    public void EncodeDecode_RoundTrips()
    {
        var code = Sample();

        Assert.Equal(code, JoinCode.Decode(code.Encode()));
    }

    /// <summary>
    /// Whitespace around a pasted code is ignored.
    /// True: a code copied with a newline still works.
    /// False: users would see a confusing refusal.
    /// </summary>
    [Fact]
    public void Decode_Whitespace_Trimmed()
    {
        var code = Sample();

        Assert.Equal(code, JoinCode.Decode("  " + code.Encode() + "\n"));
    }

    /// <summary>
    /// Junk, a wrong prefix, or a bad ID reads as null.
    /// True: a bad paste is a clean refusal.
    /// False: junk could reach the join route.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zooid1.!!!")]
    [InlineData("other.abc")]
    public void Decode_Junk_Null(string? text)
    {
        Assert.Null(JoinCode.Decode(text));
    }

    /// <summary>
    /// A code with a malformed server ID is refused.
    /// True: the joiner can always check the host key.
    /// False: a code could name no checkable server.
    /// </summary>
    [Fact]
    public void Decode_BadServerId_Null()
    {
        Assert.Null(JoinCode.Decode((Sample() with { ServerId = "NOTANID" }).Encode()));
    }

    /// <summary>
    /// A code expires at its time.
    /// True: old codes stop working.
    /// False: a leaked code would work forever.
    /// </summary>
    [Fact]
    public void Expired_AtExpiry_True()
    {
        var code = Sample();

        Assert.False(code.Expired(DateTimeOffset.FromUnixTimeSeconds(code.ExpiresUnix - 1)));
        Assert.True(code.Expired(DateTimeOffset.FromUnixTimeSeconds(code.ExpiresUnix)));
    }
}
