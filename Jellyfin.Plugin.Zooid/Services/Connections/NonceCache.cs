using System;
using System.Collections.Concurrent;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Remembers the one-time values of signed requests for as long as their time is accepted, so none can be sent twice.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class NonceCache
{
    /// <summary>How far a request's time may be from this server's, after the connection's clock offset.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private const int MaxPerSender = 100_000;

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, DateTimeOffset>> _seen = new(StringComparer.Ordinal);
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
        var now = _time.GetUtcNow();
        var seen = _seen.GetOrAdd(sender, _ => new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal));
        if (seen.Count > MaxPerSender)
        {
            Sweep(seen, now);
        }

        return seen.TryAdd(nonce, now + Window + Window);
    }

    /// <summary>
    /// Forgets every nonce past its window.
    /// </summary>
    public void Sweep()
    {
        var now = _time.GetUtcNow();
        foreach (var seen in _seen.Values)
        {
            Sweep(seen, now);
        }
    }

    private static void Sweep(ConcurrentDictionary<string, DateTimeOffset> seen, DateTimeOffset now)
    {
        foreach (var gone in seen.Where(e => e.Value <= now).Select(e => e.Key).ToList())
        {
            seen.TryRemove(gone, out _);
        }
    }
}
