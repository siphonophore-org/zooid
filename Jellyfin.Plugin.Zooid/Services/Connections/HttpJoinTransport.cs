using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Sends join requests over the HTTP clients that carry the address check and the redirect refusal.
/// </summary>
[PluginService(ServiceLifetime.Singleton, ServiceType = typeof(IJoinTransport))]
public sealed class HttpJoinTransport : IJoinTransport
{
    /// <summary>The route a join request goes to.</summary>
    public const string JoinPath = "/Zooid/Connect/Join";

    private readonly IHttpClientFactory _http;
    private readonly ILogger<HttpJoinTransport> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpJoinTransport"/> class.
    /// </summary>
    /// <param name="http">Builds the HTTP clients.</param>
    /// <param name="logger">Writes log entries.</param>
    public HttpJoinTransport(IHttpClientFactory http, ILogger<HttpJoinTransport> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<(int Status, JoinAnswer? Answer)> SendAsync(string url, bool allowPrivateNetwork, JoinRequest request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        ArgumentNullException.ThrowIfNull(request);
        var refusal = await ConfigurationUtilities.ValidateServerUrlForSsrfAsync(url, allowPrivateNetwork, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
        {
            _logger.LogWarning("Did not send a join to {Url}: {Reason}", FormatUtilities.SanitizeForLog(url), refusal);
            return (400, null);
        }

        var client = _http.CreateClient(allowPrivateNetwork ? SourceServerClient.HttpClientName : SourceServerClient.PublicHttpClientName);
        try
        {
            using var response = await client.PostAsJsonAsync(new Uri(url.TrimEnd('/') + JoinPath), request, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status != 200)
            {
                return (status, null);
            }

            var answer = await response.Content.ReadFromJsonAsync<JoinAnswer>(SourceServerClient.PeerJsonOptions, cancellationToken).ConfigureAwait(false);
            return (200, answer);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Could not reach {Url} to join: {Reason}", FormatUtilities.SanitizeForLog(url), FormatUtilities.SanitizeForLog(ex.Message));
            return (503, null);
        }
    }

    /// <inheritdoc />
    public async Task<int> SendTicketJoinAsync(string url, bool allowPrivateNetwork, TicketJoin join, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        ArgumentNullException.ThrowIfNull(join);
        var refusal = await ConfigurationUtilities.ValidateServerUrlForSsrfAsync(url, allowPrivateNetwork, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
        {
            _logger.LogWarning("Did not send an introduction to {Url}: {Reason}", FormatUtilities.SanitizeForLog(url), refusal);
            return 400;
        }

        var client = _http.CreateClient(allowPrivateNetwork ? SourceServerClient.HttpClientName : SourceServerClient.PublicHttpClientName);
        try
        {
            using var response = await client.PostAsJsonAsync(new Uri(url.TrimEnd('/') + IntroductionService.TicketJoinPath), join, cancellationToken).ConfigureAwait(false);
            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Could not reach {Url} for an introduction: {Reason}", FormatUtilities.SanitizeForLog(url), FormatUtilities.SanitizeForLog(ex.Message));
            return 503;
        }
    }
}
