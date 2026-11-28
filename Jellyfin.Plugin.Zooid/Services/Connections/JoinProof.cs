using System;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Proves a side of a join knew the code's secret, tied to both servers' keys.
/// Someone in the middle who swaps a key breaks the proof, and a leaked code cannot carry someone else's keys.
/// </summary>
public static class JoinProof
{
    /// <summary>The proof the joining server sends.</summary>
    public const string Joiner = "joiner";

    /// <summary>The proof the server that made the code sends back.</summary>
    public const string Host = "host";

    /// <summary>
    /// Makes one side's proof.
    /// </summary>
    /// <param name="secret">The code's secret.</param>
    /// <param name="side">Which side proves, <see cref="Joiner"/> or <see cref="Host"/>.</param>
    /// <param name="host">The keys of the server that made the code.</param>
    /// <param name="joiner">The keys of the joining server.</param>
    /// <returns>The proof, in base64url.</returns>
    public static string Make(byte[] secret, string side, PublicIdentity host, PublicIdentity joiner)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentException.ThrowIfNullOrEmpty(side);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(joiner);
        var text = string.Join(
            '\n',
            "ZOOID-JOIN-1",
            side,
            host.ServerId,
            host.SigningPublicKey,
            host.ExchangePublicKey,
            joiner.ServerId,
            joiner.SigningPublicKey,
            joiner.ExchangePublicKey);
        return RequestSignature.Base64Url(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>
    /// Checks one side's proof in fixed time.
    /// </summary>
    /// <param name="secret">The code's secret.</param>
    /// <param name="side">Which side proves.</param>
    /// <param name="host">The keys of the server that made the code.</param>
    /// <param name="joiner">The keys of the joining server.</param>
    /// <param name="proof">The proof that was sent.</param>
    /// <returns><c>true</c> when it matches.</returns>
    public static bool Check(byte[] secret, string side, PublicIdentity host, PublicIdentity joiner, string? proof)
    {
        if (string.IsNullOrEmpty(proof))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Make(secret, side, host, joiner));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(proof));
    }
}
