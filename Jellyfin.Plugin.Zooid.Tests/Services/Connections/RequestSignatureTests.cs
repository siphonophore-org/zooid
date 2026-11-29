using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A request signature must cover every part that changes what a call does.
/// </summary>
public class RequestSignatureTests
{
    private static readonly byte[] Key = new byte[32];

    private static SignedRequestParts Parts() =>
        new("POST", "/Zooid/Catalog/Items", "b=2&a=1", "bytes=0-9", RequestSignature.BodyHash(new byte[] { 1 }), "from", "to", "nonce", 1000);

    /// <summary>
    /// A signature checks against the same parts.
    /// True: honest calls pass.
    /// False: every call would be refused.
    /// </summary>
    [Fact]
    public void SignVerify_SameParts_Passes()
    {
        var canonical = RequestSignature.CanonicalRequest(Parts());

        Assert.True(RequestSignature.Verify(Key, canonical, RequestSignature.Sign(Key, canonical)));
    }

    /// <summary>
    /// Changing any part breaks the signature.
    /// True: a request cannot be changed in flight.
    /// False: a range, query, or receiver could be swapped.
    /// </summary>
    [Fact]
    public void Verify_AnyPartChanged_Fails()
    {
        var signature = RequestSignature.Sign(Key, RequestSignature.CanonicalRequest(Parts()));
        var changed = new[]
        {
            Parts() with { Method = "GET" },
            Parts() with { Path = "/Zooid/Catalog/Other" },
            Parts() with { Query = "a=1&b=3" },
            Parts() with { Range = "bytes=0-10" },
            Parts() with { BodySha256 = RequestSignature.BodyHash(new byte[] { 2 }) },
            Parts() with { From = "other" },
            Parts() with { To = "other" },
            Parts() with { Nonce = "other" },
            Parts() with { UnixTime = 1001 },
        };

        foreach (var parts in changed)
        {
            Assert.False(RequestSignature.Verify(Key, RequestSignature.CanonicalRequest(parts), signature));
        }
    }

    /// <summary>
    /// Query order does not change the signature.
    /// True: clients may order pairs freely.
    /// False: honest calls would fail on order.
    /// </summary>
    [Fact]
    public void CanonicalQuery_OrderIndependent()
    {
        Assert.Equal(RequestSignature.CanonicalQuery("?b=2&a=1"), RequestSignature.CanonicalQuery("a=1&b=2"));
    }

    /// <summary>
    /// An answer signature is tied to its request's nonce.
    /// True: an answer cannot be reused for another request.
    /// False: an old answer could be replayed.
    /// </summary>
    [Fact]
    public void CanonicalAnswer_OtherNonce_Fails()
    {
        var answer = new SignedAnswerParts(200, RequestSignature.BodyHash([]), "to", "from", "nonce", 1000);
        var signature = RequestSignature.Sign(Key, RequestSignature.CanonicalAnswer(answer));

        Assert.False(RequestSignature.Verify(Key, RequestSignature.CanonicalAnswer(answer with { RequestNonce = "other" }), signature));
    }

    /// <summary>
    /// A missing signature fails.
    /// True: unsigned calls are refused.
    /// False: dropping the header would pass.
    /// </summary>
    [Fact]
    public void Verify_Missing_Fails()
    {
        Assert.False(RequestSignature.Verify(Key, "x", null));
    }

    /// <summary>
    /// Base64url text with no padding turns back into the base64 of the same bytes, for every length.
    /// True: a signature carried in a URL can be checked.
    /// False: a permit or vouch whose signature needs padding would never pass.
    /// </summary>
    /// <param name="length">How many bytes are encoded.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(64)]
    public void FromBase64Url_RoundTrips(int length)
    {
        var bytes = Enumerable.Range(0, length).Select(i => (byte)(250 - i)).ToArray();

        var back = RequestSignature.FromBase64Url(RequestSignature.Base64Url(bytes));

        Assert.Equal(bytes, Convert.FromBase64String(back));
    }
}
