using System;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Derives the keys one connection uses from the secret its two servers share, one key per use.
/// </summary>
public static class PairKeys
{
    /// <summary>The use that signs requests and their answers.</summary>
    public const string Requests = "requests";

    /// <summary>The use that proves a new address belongs to the server.</summary>
    public const string Prove = "prove";

    /// <summary>
    /// Derives one key of a connection. Both servers get the same key, whichever side asks.
    /// </summary>
    /// <param name="sharedSecret">The raw secret from <see cref="IdentityKeys.SharedSecret"/>.</param>
    /// <param name="serverA">One server's ID.</param>
    /// <param name="serverB">The other server's ID.</param>
    /// <param name="counter">The connection's rekey counter. Raising it gives new keys.</param>
    /// <param name="use">What the key is for, such as <see cref="Requests"/>.</param>
    /// <returns>A 32 byte key.</returns>
    public static byte[] Derive(byte[] sharedSecret, string serverA, string serverB, int counter, string use)
    {
        ArgumentNullException.ThrowIfNull(sharedSecret);
        ArgumentException.ThrowIfNullOrEmpty(serverA);
        ArgumentException.ThrowIfNullOrEmpty(serverB);
        ArgumentException.ThrowIfNullOrEmpty(use);
        ArgumentOutOfRangeException.ThrowIfNegative(counter);

        var (low, high) = string.CompareOrdinal(serverA, serverB) <= 0 ? (serverA, serverB) : (serverB, serverA);
        var salt = Encoding.ASCII.GetBytes(low + ":" + high);
        var info = Encoding.ASCII.GetBytes("zooid/pair/" + use + "/" + counter.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, 32, salt, info);
    }
}
