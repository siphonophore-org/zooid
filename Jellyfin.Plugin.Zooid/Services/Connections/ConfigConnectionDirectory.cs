using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Finds connections in the plugin configuration.
/// </summary>
[PluginService(ServiceLifetime.Singleton, ServiceType = typeof(IConnectionDirectory))]
public sealed class ConfigConnectionDirectory : IConnectionDirectory
{
    private readonly IPluginConfigurationManager _config;
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigConnectionDirectory"/> class.
    /// </summary>
    /// <param name="config">Reads the plugin configuration.</param>
    /// <param name="time">The clock, for the rekey overlap.</param>
    public ConfigConnectionDirectory(IPluginConfigurationManager config, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        _config = config;
        _time = time;
    }

    /// <inheritdoc />
    public ConnectionKeys? Find(string serverId)
    {
        var server = _config.Configuration.Servers.FirstOrDefault(s => string.Equals(s.Identity?.ServerId, serverId, StringComparison.Ordinal));
        return server is null ? null : KeysOf(server, _time.GetUtcNow().UtcDateTime);
    }

    /// <inheritdoc />
    public bool IsBlocked(string serverId) =>
        _config.Configuration.BlockedServerIds.Contains(serverId, StringComparer.Ordinal);

    /// <summary>
    /// Reads a connection's keys from its server entry.
    /// </summary>
    /// <param name="server">The server entry.</param>
    /// <param name="nowUtc">The current time, for the rekey overlap.</param>
    /// <returns>Its keys, or null when it has no identity.</returns>
    public static ConnectionKeys? KeysOf(SourceServer server, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(server);
        var identity = server.Identity;
        if (identity is null || string.IsNullOrEmpty(identity.ServerId))
        {
            return null;
        }

        int? previous = identity.PreviousCounter >= 0 && identity.PreviousCounterUntilUtc > nowUtc ? identity.PreviousCounter : null;
        return new ConnectionKeys(
            identity.ServerId,
            identity.SigningPublicKey,
            identity.ExchangePublicKey,
            identity.InstallMarker,
            identity.Counter,
            previous,
            identity.Accepted,
            server.IsEnabled,
            server.AddressLock.ToList());
    }
}
