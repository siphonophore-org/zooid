using System;
using System.Collections.Concurrent;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Remembers the one-time values of signed requests for as long as their time is accepted, so none can be sent twice.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class NonceCache
{
    /// <summary>How far a request's time may be from this server's, after the connection's clock offset.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    // Dropping a live nonce would let its request be sent twice, so this is far past what one connection can send in the window.
    private const int MaxPerSender = 1_000_000;

    private readonly ConcurrentDictionary<string, ExpiringMap<string, byte>> _seen = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="NonceCache"/> class.
    /// </summary>
    /// <param name="time">The clock.</param>
    public NonceCache(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    /// <summary>
    /// Records a nonce, refusing one already seen from that sender within the window.
    /// </summary>
    /// <param name="sender">The sender's server ID.</param>
    /// <param name="nonce">The request's nonce.</param>
    /// <returns><c>true</c> the first time, <c>false</c> for a repeat.</returns>
    public bool TryUse(string sender, string nonce)
    {
        ArgumentException.ThrowIfNullOrEmpty(sender);
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        return _seen.GetOrAdd(sender, _ => new ExpiringMap<string, byte>(MaxPerSender, Window + Window, _time, StringComparer.Ordinal)).TryAdd(nonce, 0);
    }
}
