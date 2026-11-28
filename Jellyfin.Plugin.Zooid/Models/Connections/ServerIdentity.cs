namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// This server's own keys, made once at install. The server ID is a hash of the signing public key.
/// </summary>
public sealed class ServerIdentity
{
    /// <summary>Gets or sets the signing private key, as PKCS #8 in base64.</summary>
    public string SigningPrivateKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the signing public key, as SubjectPublicKeyInfo in base64.</summary>
    public string SigningPublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the key exchange private key, as PKCS #8 in base64.</summary>
    public string ExchangePrivateKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the key exchange public key, as SubjectPublicKeyInfo in base64.</summary>
    public string ExchangePublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the random marker of this install, so a cloned server can be told apart from the original.</summary>
    public string InstallMarker { get; set; } = string.Empty;

    /// <summary>Gets or sets when the identity was made, in UTC.</summary>
    public System.DateTime CreatedUtc { get; set; }

    /// <summary>Gets a value indicating whether the identity holds every key.</summary>
    public bool IsComplete =>
        SigningPrivateKey.Length > 0 && SigningPublicKey.Length > 0
        && ExchangePrivateKey.Length > 0 && ExchangePublicKey.Length > 0
        && InstallMarker.Length > 0;
}
