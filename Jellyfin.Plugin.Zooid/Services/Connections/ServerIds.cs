using System;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Turns a signing public key into a server ID and a fingerprint, so an ID can never be claimed without its key.
/// </summary>
public static class ServerIds
{
    /// <summary>The number of characters in a server ID.</summary>
    public const int Length = 32;

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    /// <summary>
    /// Makes the server ID that belongs to a signing public key.
    /// </summary>
    /// <param name="signingPublicKey">The signing public key, as SubjectPublicKeyInfo in base64.</param>
    /// <returns>The 32 character server ID.</returns>
    public static string FromSigningKey(string signingPublicKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(signingPublicKey);
        var hash = SHA256.HashData(Convert.FromBase64String(signingPublicKey));
        return Base32(hash.AsSpan(0, 20));
    }

    /// <summary>
    /// Checks that a server ID belongs to a signing public key.
    /// </summary>
    /// <param name="serverId">The ID a server claims.</param>
    /// <param name="signingPublicKey">The signing public key it presented, in base64.</param>
    /// <returns><c>true</c> when the ID is the key's own.</returns>
    public static bool Matches(string? serverId, string? signingPublicKey)
    {
        if (string.IsNullOrEmpty(serverId) || string.IsNullOrEmpty(signingPublicKey))
        {
            return false;
        }

        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(FromSigningKey(signingPublicKey)),
                Encoding.ASCII.GetBytes(serverId));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks that a value has the shape of a server ID.
    /// </summary>
    /// <param name="serverId">The value to check.</param>
    /// <returns><c>true</c> when it is 32 characters of the ID alphabet.</returns>
    public static bool WellFormed(string? serverId)
    {
        if (serverId is null || serverId.Length != Length)
        {
            return false;
        }

        foreach (var c in serverId)
        {
            if (!Alphabet.Contains(c, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Makes the short code admins compare when two servers connect, such as <c>ABCD-EFGH-JKLM</c>.
    /// </summary>
    /// <param name="serverId">The server ID.</param>
    /// <returns>The fingerprint, three groups of four.</returns>
    public static string Fingerprint(string serverId)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverId);
        var upper = serverId.ToUpperInvariant();
        return string.Join('-', upper[..4], upper[4..8], upper[8..12]);
    }

    /// <summary>
    /// Encodes bytes as lowercase RFC 4648 base32 with no padding.
    /// </summary>
    /// <param name="data">The bytes to encode.</param>
    /// <returns>The encoded text.</returns>
    public static string Base32(ReadOnlySpan<byte> data)
    {
        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                output.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            output.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return output.ToString();
    }
}
