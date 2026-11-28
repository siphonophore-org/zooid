using System;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Proves a side of a join knew the code's secret, tied to the servers' keys.
/// Someone in the middle who swaps a key breaks the proof, and a leaked code cannot carry someone else's keys.
/// </summary>
public static class JoinProof
{
    /// <summary>
    /// Makes the joiner's proof. The joiner knows only the host's ID from the code, which the host's signing key must hash to.
    /// </summary>
    /// <param name="secret">The code's secret.</param>
    /// <param name="hostId">The host's ID, from the code.</param>
    /// <param name="joiner">The joining server's keys.</param>
    /// <returns>The proof, in base64url.</returns>
    public static string Joiner(byte[] secret, string hostId, PublicIdentity joiner)
    {
        ArgumentNullException.ThrowIfNull(joiner);
        return Mac(secret, "joiner", hostId, joiner.ServerId, joiner.SigningPublicKey, joiner.ExchangePublicKey, joiner.InstallMarker);
    }

    /// <summary>
    /// Makes the host's proof, which covers both servers' whole keys.
    /// </summary>
    /// <param name="secret">The code's secret.</param>
    /// <param name="host">The host's keys.</param>
    /// <param name="joiner">The joining server's keys.</param>
    /// <returns>The proof, in base64url.</returns>
    public static string Host(byte[] secret, PublicIdentity host, PublicIdentity joiner)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(joiner);
        return Mac(secret, "host", host.ServerId, host.SigningPublicKey, host.ExchangePublicKey, host.InstallMarker, joiner.ServerId, joiner.SigningPublicKey, joiner.ExchangePublicKey, joiner.InstallMarker);
    }

    /// <summary>
    /// Compares a proof with the one expected, in fixed time.
    /// </summary>
    /// <param name="expected">The proof this server worked out.</param>
    /// <param name="given">The proof that was sent.</param>
    /// <returns><c>true</c> when they match.</returns>
    public static bool Same(string expected, string? given) =>
        !string.IsNullOrEmpty(given)
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(given));

    private static string Mac(byte[] secret, params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var text = "ZOOID-JOIN-1\n" + string.Join('\n', parts);
        return RequestSignature.Base64Url(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));
    }
}
