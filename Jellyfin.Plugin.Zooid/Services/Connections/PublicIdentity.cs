using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// The public half of a server's identity, which it hands to servers it connects to.
/// </summary>
/// <param name="ServerId">The server ID, a hash of the signing key.</param>
/// <param name="SigningPublicKey">The signing public key, in base64.</param>
/// <param name="ExchangePublicKey">The key exchange public key, in base64.</param>
/// <param name="InstallMarker">The install's random marker.</param>
public sealed record PublicIdentity(string ServerId, string SigningPublicKey, string ExchangePublicKey, string InstallMarker)
{
    /// <summary>
    /// Takes the public half of an identity.
    /// </summary>
    /// <param name="identity">The whole identity.</param>
    /// <returns>Its public half.</returns>
    public static PublicIdentity Of(ServerIdentity identity)
    {
        System.ArgumentNullException.ThrowIfNull(identity);
        return new PublicIdentity(ServerIds.FromSigningKey(identity.SigningPublicKey), identity.SigningPublicKey, identity.ExchangePublicKey, identity.InstallMarker);
    }

    /// <summary>Gets a value indicating whether the server ID is the signing key's own.</summary>
    public bool IsGenuine => ServerIds.Matches(ServerId, SigningPublicKey);
}
