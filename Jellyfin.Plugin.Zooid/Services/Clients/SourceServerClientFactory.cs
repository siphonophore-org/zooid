using System;
using System.Net.Http;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Builds a <see cref="SourceServerClient"/> for a connected server entry, after checking its Server URL against the SSRF guard.
/// Every request the client sends names the connection, so the HTTP client's handlers sign it.
/// </summary>
[PluginService(ServiceLifetime.Singleton, ServiceType = typeof(ISourceServerClientFactory))]
public class SourceServerClientFactory : ISourceServerClientFactory
{
    private readonly IHttpMessageHandlerFactory _handlers;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IPluginConfigurationManager _configManager;
    private readonly UrlChooser _urls;

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceServerClientFactory"/> class.
    /// </summary>
    /// <param name="handlers">Builds the handler chains of the named HTTP clients, which carry the SSRF guard and the signing handler.</param>
    /// <param name="loggerFactory">Builds each client's logger.</param>
    /// <param name="configManager">Reads the plugin version.</param>
    /// <param name="urls">Orders each server's addresses, so a call moves on to an alternative URL.</param>
    public SourceServerClientFactory(
        IHttpMessageHandlerFactory handlers,
        ILoggerFactory loggerFactory,
        IPluginConfigurationManager configManager,
        UrlChooser urls)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(urls);
        _urls = urls;

        _handlers = handlers;
        _loggerFactory = loggerFactory;
        _configManager = configManager;
    }

    /// <inheritdoc />
    public SourceServerClient Create(Models.Configuration.SourceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (ConfigConnectionDirectory.KeysOf(server) is not { Accepted: true })
        {
            throw new ArgumentException($"Server '{server.DisplayName}' is not connected", nameof(server));
        }

        var ssrfError = ConfigurationUtilities.ValidateServerUrlForSsrf(server.Url, server.AllowPrivateNetwork);
        if (ssrfError != null)
        {
            throw new ArgumentException($"Invalid source server URL: {ssrfError}", nameof(server));
        }

        // Each named chain applies the private network rule again at connect time, when a name resolves.
        var failover = new UrlFailoverHandler(server, _urls, _handlers.CreateHandler(SourceServerClient.HttpClientName), _handlers.CreateHandler(SourceServerClient.PublicHttpClientName));
        var named = new ConnectionOptionHandler(() => ConfigConnectionDirectory.KeysOf(server)) { InnerHandler = failover };
#pragma warning disable RS0030 // The client only wraps handlers the factory pools, so it opens no connections of its own.
        var httpClient = new HttpClient(named, disposeHandler: false) { Timeout = SourceServerClient.AnswerLimit };
#pragma warning restore RS0030
        return new SourceServerClient(
            _loggerFactory.CreateLogger<SourceServerClient>(),
            httpClient,
            server.Url,
            _configManager.PluginVersion);
    }
}
