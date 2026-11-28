using System;
using System.Collections.Concurrent;
using System.Net;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Limits how often one address may call the routes open before two servers share a key, so codes cannot be guessed.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class JoinRateLimiter
{
    /// <summary>The most calls one address may make in a window.</summary>
    public const int PerWindow = 20;

    /// <summary>How long a window lasts.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> _calls = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="JoinRateLimiter"/> class.
    /// </summary>
    /// <param name="time">The clock.</param>
    public JoinRateLimiter(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    /// <summary>
    /// Counts a call from an address.
    /// </summary>
    /// <param name="address">The caller's address, or null when unknown.</param>
    /// <returns><c>true</c> while the address is under its limit.</returns>
    public bool TryCall(IPAddress? address)
    {
        var key = address?.ToString() ?? "unknown";
        var now = _time.GetUtcNow();
        if (_calls.Count > 10_000)
        {
            _calls.Clear();
        }

        var entry = _calls.AddOrUpdate(
            key,
            _ => (now, 1),
            (_, old) => now - old.Start >= Window ? (now, 1) : (old.Start, old.Count + 1));
        return entry.Count <= PerWindow;
    }
}
