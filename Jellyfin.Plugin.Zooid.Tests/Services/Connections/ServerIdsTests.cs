using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A server ID must belong to exactly one signing key, so no server can claim another's ID.
/// </summary>
public class ServerIdsTests
{
    /// <summary>
    /// The ID of a key is well formed and matches that key.
    /// True: a server can prove its ID with its key.
    /// False: every identity check would refuse genuine servers.
    /// </summary>
    [Fact]
    public void FromSigningKey_OwnKey_MatchesAndIsWellFormed()
    {
        var identity = IdentityKeys.Create(DateTime.UtcNow);

        var id = ServerIds.FromSigningKey(identity.SigningPublicKey);

        Assert.True(ServerIds.WellFormed(id));
        Assert.True(ServerIds.Matches(id, identity.SigningPublicKey));
    }

    /// <summary>
    /// Another key never matches an ID.
    /// True: a server cannot pose as another by sending its ID.
    /// False: anyone could claim any server's ID.
    /// </summary>
    [Fact]
    public void Matches_OtherKey_False()
    {
        var a = IdentityKeys.Create(DateTime.UtcNow);
        var b = IdentityKeys.Create(DateTime.UtcNow);

        Assert.False(ServerIds.Matches(ServerIds.FromSigningKey(a.SigningPublicKey), b.SigningPublicKey));
    }

    /// <summary>
    /// Bad input never matches and never throws.
    /// True: a malformed claim is a plain refusal.
    /// False: a bad header could crash a request.
    /// </summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("abc", "not base64!!")]
    [InlineData("", "AAAA")]
    public void Matches_BadInput_False(string? id, string? key)
    {
        Assert.False(ServerIds.Matches(id, key));
    }

    /// <summary>
    /// Only 32 characters of the base32 alphabet are an ID.
    /// True: odd values are refused before any key work.
    /// False: uppercase or short IDs would slip into stores.
    /// </summary>
    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyz234567", true)]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567", false)]
    [InlineData("abc", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyz234561", false)]
    public void WellFormed_Shapes(string id, bool expected)
    {
        Assert.Equal(expected, ServerIds.WellFormed(id));
    }

    /// <summary>
    /// A fingerprint is three groups of four from the ID's start.
    /// True: admins compare a short stable code.
    /// False: the code shown on two screens would differ.
    /// </summary>
    [Fact]
    public void Fingerprint_ThreeGroupsOfFour()
    {
        Assert.Equal("ABCD-EFGH-IJKL", ServerIds.Fingerprint("abcdefghijklmnopqrstuvwxyz234567"));
    }

    /// <summary>
    /// Base32 follows RFC 4648 in lowercase with no padding.
    /// True: IDs read the same on every build.
    /// False: two servers could compute different IDs for one key.
    /// </summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("f", "my")]
    [InlineData("foobar", "mzxw6ytboi")]
    public void Base32_Rfc4648Vectors(string input, string expected)
    {
        Assert.Equal(expected, ServerIds.Base32(System.Text.Encoding.ASCII.GetBytes(input)));
    }
}
