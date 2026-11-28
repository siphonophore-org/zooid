using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Sends one signed call to a connected server, over the HTTP client its entry allows.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class PeerCaller
{
    private readonly IHttpClientFactory _http;
    private readonly UrlChooser _urls;
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeerCaller"/> class.
    /// </summary>
    /// <param name="http">Builds the HTTP clients, which sign requests that name a connection.</param>
    /// <param name="urls">Picks which of a server's addresses to call.</param>
    /// <param name="time">The clock, for the rekey overlap.</param>
    public PeerCaller(IHttpClientFactory http, UrlChooser urls, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(urls);
        ArgumentNullException.ThrowIfNull(time);
        _http = http;
        _urls = urls;
        _time = time;
    }

    /// <summary>
    /// Sends a signed call with an optional JSON body.
    /// </summary>
    /// <param name="server">The connection's server entry.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The route, starting with <c>/Zooid/</c>.</param>
    /// <param name="body">The body to send as JSON, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="idempotent">Whether the route is safe to send twice, so a timeout may try the next address.</param>
    /// <returns>The answer. The caller disposes it.</returns>
    /// <exception cref="InvalidOperationException">The entry has no accepted identity.</exception>
    public async Task<HttpResponseMessage> SendAsync(SourceServer server, HttpMethod method, string path, object? body, CancellationToken cancellationToken, bool idempotent = false)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrEmpty(path);
        var keys = ConfigConnectionDirectory.KeysOf(server, _time.GetUtcNow().UtcDateTime)
            ?? throw new InvalidOperationException("The server is not connected.");
        HttpRequestException? last = null;
        foreach (var (url, allowPrivate) in _urls.Order(server))
        {
            using var request = new HttpRequestMessage(method, new Uri(url + path));
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType());
            }

            request.Options.Set(ZooidSigningHandler.Connection, keys);
            var client = _http.CreateClient(allowPrivate ? SourceServerClient.HttpClientName : SourceServerClient.PublicHttpClientName);
            try
            {
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                _urls.Worked(server, url);
                return response;
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError)
            {
                _urls.Failed(url);
                last = ex;
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _urls.Failed(url);
                if (!UrlChooser.MayMoveOn(method, connected: true, idempotent))
                {
                    throw new HttpRequestException("The server did not answer in time.", ex);
                }

                last = new HttpRequestException("The server did not answer in time.", ex);
            }
        }

        throw last ?? new HttpRequestException("The server has no address.");
    }
}
