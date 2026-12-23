using System;
using System.Net;
using System.Net.Sockets;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Limits how often one caller may use the routes open before two servers share a key, so codes cannot be guessed.
/// An IPv6 caller is counted by its /64 network, since one host can use any address in it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class JoinRateLimiter
{
    /// <summary>The most calls one caller may make in a window.</summary>
    public const int PerWindow = 20;

    /// <summary>How long a window lasts.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    // A call from no known address counts under this one network, so all of them share a limit.
    private static readonly IPNetwork Unknown = new(IPAddress.Any, 0);

    private readonly SlidingWindowLimiter<IPNetwork> _calls;

    /// <summary>
    /// Initializes a new instance of the <see cref="JoinRateLimiter"/> class.
    /// </summary>
    /// <param name="time">The clock.</param>
    public JoinRateLimiter(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _calls = new SlidingWindowLimiter<IPNetwork>(PerWindow, Window, time: time);
    }

    /// <summary>
    /// Counts a call from an address.
    /// </summary>
    /// <param name="address">The caller's address, or null when unknown.</param>
    /// <returns><c>true</c> while the caller is under its limit.</returns>
    public bool TryCall(IPAddress? address)
    {
        if (address is null)
        {
            return _calls.TryAcquire(Unknown);
        }

        address = IpAddresses.Normalize(address);
        return _calls.TryAcquire(IpAddresses.NetworkOf(address, address.AddressFamily == AddressFamily.InterNetworkV6 ? 64 : 32));
    }
}
