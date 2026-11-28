using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// What request checks need to know about one connection.
/// </summary>
/// <param name="ServerId">The other server's ID.</param>
/// <param name="SigningPublicKey">Its signing public key, in base64.</param>
/// <param name="ExchangePublicKey">Its key exchange public key, in base64.</param>
/// <param name="InstallMarker">Its install marker, to spot a clone.</param>
/// <param name="Counter">The connection's current rekey counter.</param>
/// <param name="PreviousCounter">The counter before the last rekey, still accepted for a short while, or null.</param>
/// <param name="Accepted">Whether this server accepted the connection.</param>
/// <param name="Enabled">Whether the connection is on.</param>
/// <param name="AddressLock">The addresses or ranges it may call from. Empty means anywhere.</param>
public sealed record ConnectionKeys(
    string ServerId,
    string SigningPublicKey,
    string ExchangePublicKey,
    string InstallMarker,
    int Counter,
    int? PreviousCounter,
    bool Accepted,
    bool Enabled,
    IReadOnlyList<string> AddressLock);
