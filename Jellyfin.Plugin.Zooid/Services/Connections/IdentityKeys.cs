using System;
using System.Security.Cryptography;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Makes, signs with, and checks the P-256 keys a server identity holds.
/// </summary>
public static class IdentityKeys
{
    /// <summary>
    /// Makes a new identity with fresh signing and key exchange key pairs.
    /// </summary>
    /// <param name="now">The time to record it as made.</param>
    /// <returns>The new identity.</returns>
    public static ServerIdentity Create(DateTime now)
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var exchange = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return new ServerIdentity
        {
            SigningPrivateKey = Convert.ToBase64String(signing.ExportPkcs8PrivateKey()),
            SigningPublicKey = Convert.ToBase64String(signing.ExportSubjectPublicKeyInfo()),
            ExchangePrivateKey = Convert.ToBase64String(exchange.ExportPkcs8PrivateKey()),
            ExchangePublicKey = Convert.ToBase64String(exchange.ExportSubjectPublicKeyInfo()),
            InstallMarker = SecretCompare.NewTokenHex(16),
            CreatedUtc = DateTime.SpecifyKind(now, DateTimeKind.Utc),
        };
    }

    /// <summary>
    /// Signs data with an identity's signing key.
    /// </summary>
    /// <param name="identity">The identity whose key signs.</param>
    /// <param name="data">The bytes to sign.</param>
    /// <returns>The signature, in base64.</returns>
    public static string Sign(ServerIdentity identity, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(identity);
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(identity.SigningPrivateKey), out _);
        return Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    /// <summary>
    /// Checks a signature against a signing public key.
    /// </summary>
    /// <param name="signingPublicKey">The signer's public key, in base64.</param>
    /// <param name="data">The bytes that were signed.</param>
    /// <param name="signature">The signature, in base64.</param>
    /// <returns><c>true</c> when the signature is good.</returns>
    public static bool Verify(string? signingPublicKey, ReadOnlySpan<byte> data, string? signature)
    {
        if (string.IsNullOrEmpty(signingPublicKey) || string.IsNullOrEmpty(signature))
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(signingPublicKey), out _);
            return key.VerifyData(data, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// Works out the secret two servers share from this server's exchange key and the other's public one.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="theirExchangePublicKey">The other server's exchange public key, in base64.</param>
    /// <returns>The raw shared secret, or null when their key is not a P-256 key.</returns>
    public static byte[]? SharedSecret(ServerIdentity identity, string? theirExchangePublicKey)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrEmpty(theirExchangePublicKey))
        {
            return null;
        }

        try
        {
            using var mine = ECDiffieHellman.Create();
            mine.ImportPkcs8PrivateKey(Convert.FromBase64String(identity.ExchangePrivateKey), out _);
            using var theirs = ECDiffieHellman.Create();
            theirs.ImportSubjectPublicKeyInfo(Convert.FromBase64String(theirExchangePublicKey), out _);
            if (theirs.KeySize != 256)
            {
                return null;
            }

            return mine.DeriveRawSecretAgreement(theirs.PublicKey);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
