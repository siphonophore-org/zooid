using System;
using System.Collections.Concurrent;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Works out each connection's keys once and keeps them, since a key exchange costs far more than a signature.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class PairKeyCache
{
    private readonly IdentityStore _identity;
    private readonly ConcurrentDictionary<string, byte[]> _keys = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="PairKeyCache"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    public PairKeyCache(IdentityStore identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        _identity = identity;
    }

    /// <summary>
    /// Gets one key of a connection.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <param name="exchangePublicKey">Its key exchange public key.</param>
    /// <param name="counter">The rekey counter.</param>
    /// <param name="use">The key's use, such as <see cref="PairKeys.Requests"/>.</param>
    /// <returns>The key, or null when the other key is not usable.</returns>
    public byte[]? Get(string serverId, string exchangePublicKey, int counter, string use)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverId);
        ArgumentException.ThrowIfNullOrEmpty(exchangePublicKey);
        var identity = _identity.Get();
        var mine = PublicIdentity.Of(identity).ServerId;
        var cacheKey = string.Join('|', mine, serverId, exchangePublicKey, counter, use);
        if (_keys.TryGetValue(cacheKey, out var known))
        {
            return known;
        }

        var shared = IdentityKeys.SharedSecret(identity, exchangePublicKey);
        if (shared is null)
        {
            return null;
        }

        var key = PairKeys.Derive(shared, mine, serverId, counter, use);
        _keys[cacheKey] = key;
        return key;
    }

    /// <summary>
    /// Forgets every kept key, after a new identity or a cut connection.
    /// </summary>
    public void Clear() => _keys.Clear();
}
