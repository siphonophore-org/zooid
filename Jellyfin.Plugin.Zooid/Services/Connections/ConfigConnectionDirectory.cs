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

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigConnectionDirectory"/> class.
    /// </summary>
    /// <param name="config">Reads the plugin configuration.</param>
    public ConfigConnectionDirectory(IPluginConfigurationManager config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    /// <inheritdoc />
    public ConnectionKeys? Find(string serverId)
    {
        var server = _config.Configuration.Servers.FirstOrDefault(s => string.Equals(s.Identity?.ServerId, serverId, StringComparison.Ordinal));
        return server is null ? null : KeysOf(server);
    }

    /// <inheritdoc />
    public bool IsBlocked(string serverId) =>
        _config.Configuration.BlockedServerIds.Contains(serverId, StringComparer.Ordinal);

    /// <summary>
    /// Reads a connection's keys from its server entry.
    /// </summary>
    /// <param name="server">The server entry.</param>
    /// <returns>Its keys, or null when it has no identity.</returns>
    public static ConnectionKeys? KeysOf(SourceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var identity = server.Identity;
        if (identity is null || string.IsNullOrEmpty(identity.ServerId))
        {
            return null;
        }

        return new ConnectionKeys(
            identity.ServerId,
            identity.SigningPublicKey,
            identity.ExchangePublicKey,
            identity.InstallMarker,
            identity.Accepted,
            server.IsEnabled,
            server.AddressLock.ToList());
    }
}
