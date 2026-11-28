using System;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// A server's signed yes to being introduced to one other server.
/// The introducer only carries it, so it cannot swap in its own key or introduce anyone the issuer did not agree to.
/// </summary>
/// <param name="IssuerId">The server being introduced, which signs the ticket.</param>
/// <param name="ForServerId">The server it agrees to connect to.</param>
/// <param name="IntroducerId">The server carrying the introduction.</param>
/// <param name="ExpiresUnix">When the ticket stops working, in Unix seconds.</param>
/// <param name="Nonce">A one-time value, so the issuer can refuse a ticket used twice.</param>
/// <param name="Signature">The issuer's signature, in base64.</param>
public sealed record IntroductionTicket(
    string IssuerId,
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
        var issuerId = ServerIds.FromSigningKey(issuer.SigningPublicKey);
        var expires = (now + Lifetime).ToUnixTimeSeconds();
        var nonce = RequestSignature.NewNonce();
        var signature = IdentityKeys.Sign(issuer, Encoding.UTF8.GetBytes(Text(issuerId, forServerId, introducerId, expires, nonce)));
        return new IntroductionTicket(issuerId, forServerId, introducerId, expires, nonce, signature);
    }

    /// <summary>
    /// Checks a ticket against the issuer's signing key.
    /// </summary>
    /// <param name="issuerSigningPublicKey">The issuer's signing public key, in base64.</param>
    /// <param name="forServerId">The server that must be named.</param>
    /// <param name="now">The current time.</param>
    /// <returns><c>true</c> when the key is the issuer's, the signature holds, it names that server, and it has not run out.</returns>
    public bool Check(string issuerSigningPublicKey, string forServerId, DateTimeOffset now)
    {
        if (!ServerIds.Matches(IssuerId, issuerSigningPublicKey)
            || !string.Equals(ForServerId, forServerId, StringComparison.Ordinal)
            || now.ToUnixTimeSeconds() >= ExpiresUnix)
        {
            return false;
        }

        return IdentityKeys.Verify(issuerSigningPublicKey, Encoding.UTF8.GetBytes(Text(IssuerId, ForServerId, IntroducerId, ExpiresUnix, Nonce)), Signature);
    }

    private static string Text(string issuerId, string forServerId, string introducerId, long expires, string nonce) =>
        string.Join('\n', "ZOOID-INTRO-1", issuerId, forServerId, introducerId, expires.ToString(CultureInfo.InvariantCulture), nonce);
}
