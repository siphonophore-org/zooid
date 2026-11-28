using System;
using System.Collections.Concurrent;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Keeps how far each connected server's clock is from this one, learned from its signed answers.
/// A server with a stale clock, such as a Pi before its clock syncs, then still signs and checks in the other's time.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ClockOffsets
{
    private readonly ConcurrentDictionary<string, long> _offsets = new(StringComparer.Ordinal);

    /// <summary>
    /// Records another server's time, as seen in a signed answer.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <param name="theirUnixTime">The time it signed.</param>
    /// <param name="ourUnixTime">This server's time when the answer arrived.</param>
    public void Learn(string serverId, long theirUnixTime, long ourUnixTime)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverId);
        _offsets[serverId] = theirUnixTime - ourUnixTime;
    }

    /// <summary>
    /// Gets how many seconds another server's clock is ahead of this one.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>The offset in seconds, 0 when not known.</returns>
    public long Offset(string serverId) => _offsets.TryGetValue(serverId, out var offset) ? offset : 0;

    /// <summary>
    /// Converts this server's time into another server's, for signing a request to it.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <param name="ourUnixTime">This server's time.</param>
    /// <returns>The time in the other server's clock.</returns>
    public long TheirTime(string serverId, long ourUnixTime) => ourUnixTime + Offset(serverId);

    /// <summary>
    /// Checks whether a time another server signed is close enough to this server's.
    /// </summary>
    /// <param name="theirUnixTime">The time it signed.</param>
    /// <param name="ourUnixTime">This server's time.</param>
    /// <returns><c>true</c> within <see cref="NonceCache.Window"/>.</returns>
    public static bool WithinWindow(long theirUnixTime, long ourUnixTime) =>
        Math.Abs(theirUnixTime - ourUnixTime) <= (long)NonceCache.Window.TotalSeconds;
}
