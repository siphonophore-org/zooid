using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Adds, finds, and cuts connections in the plugin configuration.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ConnectionBook
{
    private readonly IPluginConfigurationManager _config;
    private readonly PairKeyCache _keys;
    private readonly ILogger<ConnectionBook> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionBook"/> class.
    /// </summary>
    /// <param name="config">Reads and saves the plugin configuration.</param>
    /// <param name="keys">Forgets a disconnected connection's keys.</param>
    /// <param name="logger">Writes log entries.</param>
    public ConnectionBook(IPluginConfigurationManager config, PairKeyCache keys, ILogger<ConnectionBook> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _keys = keys;
        _logger = logger;
    }

    /// <summary>
    /// Finds a connection's server entry by the other server's ID.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>The entry, or null.</returns>
    public SourceServer? Find(string serverId) =>
        _config.Configuration.Servers.FirstOrDefault(s => string.Equals(s.PeerId, serverId, StringComparison.Ordinal));

    /// <summary>
    /// Adds an accepted connection, or updates the one that already exists for that server.
    /// </summary>
    /// <param name="identity">The other server's public identity, already checked.</param>
    /// <param name="name">Its name.</param>
    /// <param name="role">Its role.</param>
    /// <param name="urls">Its addresses, the main one first.</param>
    /// <param name="allowPrivateNetwork">Whether its addresses may be private network addresses.</param>
    /// <returns>The connection's server entry.</returns>
    /// <exception cref="InvalidOperationException">A server with that ID but another key is already connected, which means a clone or a new identity.</exception>
    public SourceServer Accept(PublicIdentity identity, string? name, ServerRole role, IReadOnlyList<string?>? urls, bool allowPrivateNetwork)
    {
        ArgumentNullException.ThrowIfNull(identity);
        name = CleanName(name);
        var clean = CleanUrls(urls);
        if (!identity.IsGenuine)
        {
            throw new ArgumentException("The server ID does not belong to its key.", nameof(identity));
        }

        SourceServer entry;
        lock (ConfigurationSaveLock.Sync)
        {
            var config = _config.Configuration;
            var existing = config.Servers.FirstOrDefault(s => string.Equals(s.PeerId, identity.ServerId, StringComparison.Ordinal));
            if (existing?.Identity is { } known
                && (!string.Equals(known.ExchangePublicKey, identity.ExchangePublicKey, StringComparison.Ordinal)
                    || !string.Equals(known.InstallMarker, identity.InstallMarker, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("A server with this ID is already connected with other keys.");
            }

            entry = existing ?? new SourceServer { Mode = ServerMode.Sync, IsEnabled = true, OfferDefaultLibraries = true, OfferedLibraryIds = new List<string>(config.DefaultOfferedLibraryIds) };
            entry.Name = string.IsNullOrWhiteSpace(entry.Name) ? name : entry.Name;
            entry.ServerName = name;
            entry.AllowPrivateNetwork = existing?.AllowPrivateNetwork ?? allowPrivateNetwork;
            if (clean.Count > 0)
            {
                entry.Url = clean[0];
                entry.AlternativeUrls = clean.Skip(1)
                    .Select(u => new AlternativeUrl { Url = u, AllowPrivateNetwork = entry.AllowPrivateNetwork })
                    .ToList();
            }

            entry.Identity = new ConnectionIdentity
            {
                ServerId = identity.ServerId,
                SigningPublicKey = identity.SigningPublicKey,
                ExchangePublicKey = identity.ExchangePublicKey,
                InstallMarker = identity.InstallMarker,
                Role = role,
                Accepted = true,
            };

            if (existing is null)
            {
                config.Servers.Add(entry);
            }

            _config.SaveConfiguration();
        }

        _logger.LogInformation("Connected to {Name} ({ServerId})", FormatUtilities.SanitizeForLog(name), identity.ServerId);
        return entry;
    }

    /// <summary>
    /// Cuts a connection. Copies and pool files stay, since they belong to this server.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>The disconnected connection's entry, or null when there was none.</returns>
    public SourceServer? Disconnect(string serverId)
    {
        SourceServer? removed;
        lock (ConfigurationSaveLock.Sync)
        {
            var config = _config.Configuration;
            removed = config.Servers.Find(s => string.Equals(s.PeerId, serverId, StringComparison.Ordinal));
            if (removed is not null)
            {
                config.Servers.Remove(removed);
            }

            if (string.Equals(config.ManagerServerId, serverId, StringComparison.Ordinal))
            {
                config.ManagerServerId = string.Empty;
            }

            if (removed is not null)
            {
                _config.SaveConfiguration();
            }
        }

        _keys.Clear();
        return removed;
    }

    /// <summary>
    /// Checks whether a server is this server's manager.
    /// </summary>
    /// <param name="serverId">The server ID.</param>
    /// <returns><c>true</c> when it manages this server.</returns>
    public bool IsManager(string serverId) =>
        !string.IsNullOrEmpty(serverId) && string.Equals(_config.Configuration.ManagerServerId, serverId, StringComparison.Ordinal);

    // A name and addresses come from the other server, so only a short name and a few absolute web addresses are kept.
    private const int MaxNameLength = 100;
    private const int MaxUrls = 8;
    private const int MaxUrlLength = 2048;

    private static string CleanName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : trimmed;
    }

    private static List<string> CleanUrls(IReadOnlyList<string?>? urls)
        => (urls ?? Array.Empty<string?>())
            .Where(u => !string.IsNullOrWhiteSpace(u) && u.Length <= MaxUrlLength)
            .Select(u => u!.Trim().TrimEnd('/'))
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxUrls)
            .ToList();
}
