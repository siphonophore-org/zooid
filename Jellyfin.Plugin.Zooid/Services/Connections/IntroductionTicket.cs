using System;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// A server's signed yes to being introduced to one other server, carrying its own keys.
/// The introducer only carries it, so it cannot swap in a key or introduce anyone the issuer did not agree to.
/// </summary>
/// <param name="IssuerId">The server being introduced, which signs the ticket.</param>
/// <param name="SigningPublicKey">The issuer's signing public key, which its ID is a hash of.</param>
/// <param name="ExchangePublicKey">The issuer's key exchange public key.</param>
/// <param name="InstallMarker">The issuer's install marker.</param>
/// <param name="ForServerId">The server it agrees to connect to.</param>
/// <param name="IntroducerId">The server carrying the introduction.</param>
/// <param name="ExpiresUnix">When the ticket stops working, in Unix seconds.</param>
/// <param name="Nonce">A one-time value, so the issuer can refuse a ticket used twice.</param>
/// <param name="Signature">The issuer's signature, in base64.</param>
public sealed record IntroductionTicket(
    string IssuerId,
    string SigningPublicKey,
    string ExchangePublicKey,
    string InstallMarker,
    string ForServerId,
    string IntroducerId,
    long ExpiresUnix,
    string Nonce,
    string Signature)
{
    /// <summary>How long a ticket lasts.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);

    /// <summary>
    /// Makes and signs a ticket.
    /// </summary>
    /// <param name="issuer">The identity of the server being introduced.</param>
    /// <param name="forServerId">The server it agrees to connect to.</param>
    /// <param name="introducerId">The server carrying it.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The signed ticket.</returns>
    public static IntroductionTicket Issue(ServerIdentity issuer, string forServerId, string introducerId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        var me = PublicIdentity.Of(issuer);
        var expires = (now + Lifetime).ToUnixTimeSeconds();
        var nonce = RequestSignature.NewNonce();
        var unsigned = new IntroductionTicket(me.ServerId, me.SigningPublicKey, me.ExchangePublicKey, me.InstallMarker, forServerId, introducerId, expires, nonce, string.Empty);
        return unsigned with { Signature = IdentityKeys.Sign(issuer, Encoding.UTF8.GetBytes(unsigned.Text())) };
    }

    /// <summary>
    /// Checks a ticket: the key is the issuer's own, the signature holds, it names that server, and it has not run out.
    /// </summary>
    /// <param name="forServerId">The server that must be named.</param>
    /// <param name="now">The current time.</param>
    /// <returns><c>true</c> when the ticket is good.</returns>
    public bool Check(string forServerId, DateTimeOffset now)
    {
        if (!ServerIds.Matches(IssuerId, SigningPublicKey)
            || !string.Equals(ForServerId, forServerId, StringComparison.Ordinal)
            || now.ToUnixTimeSeconds() >= ExpiresUnix)
        {
            return false;
        }

        return IdentityKeys.Verify(SigningPublicKey, Encoding.UTF8.GetBytes(Text()), Signature);
    }

    /// <summary>
    /// Gets the issuer's public identity the ticket carries.
    /// </summary>
    /// <returns>The identity.</returns>
    public PublicIdentity Issuer() => new(IssuerId, SigningPublicKey, ExchangePublicKey, InstallMarker);

    private string Text() =>
        string.Join(
            '\n',
            "ZOOID-INTRO-1",
            IssuerId,
            SigningPublicKey,
            ExchangePublicKey,
            InstallMarker,
            ForServerId,
            IntroducerId,
            ExpiresUnix.ToString(CultureInfo.InvariantCulture),
            Nonce);
}
