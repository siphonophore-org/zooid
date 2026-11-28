using System;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// This server's hybrid clock. Each local edit gets a stamp later than every stamp the server made or saw.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HybridClock
{
    private readonly object _lock = new();
    private readonly TimeProvider _time;
    private readonly Func<string> _serverId;
    private long _wall;
    private int _counter;

    /// <summary>
    /// Initializes a new instance of the <see cref="HybridClock"/> class.
    /// </summary>
    /// <param name="time">The wall clock.</param>
    /// <param name="identity">Gives this server's ID.</param>
    public HybridClock(TimeProvider time, Connections.IdentityStore identity)
        : this(time, (identity ?? throw new ArgumentNullException(nameof(identity))).ServerId)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HybridClock"/> class with a fixed server ID.
    /// </summary>
    /// <param name="time">The wall clock.</param>
    /// <param name="serverId">Gives this server's ID.</param>
    public HybridClock(TimeProvider time, Func<string> serverId)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(serverId);
        _time = time;
        _serverId = serverId;
    }

    /// <summary>
    /// Stamps an edit made on this server.
    /// </summary>
    /// <returns>A stamp later than any before it.</returns>
    public HybridStamp Next()
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            if (now > _wall)
            {
                _wall = now;
                _counter = 0;
            }
            else
            {
                _counter++;
            }

            return new HybridStamp(_wall, _counter, _serverId());
        }
    }

    /// <summary>
    /// Notes a stamp from another server, so this server's next stamp is later than it, even with a slow clock.
    /// </summary>
    /// <param name="seen">The stamp that arrived.</param>
    public void Observe(HybridStamp seen)
    {
        ArgumentNullException.ThrowIfNull(seen);
        lock (_lock)
        {
            if (seen.WallMs > _wall || (seen.WallMs == _wall && seen.Counter > _counter))
            {
                _wall = seen.WallMs;
                _counter = seen.Counter;
            }
        }
    }
}
