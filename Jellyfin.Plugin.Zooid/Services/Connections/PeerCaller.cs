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
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeerCaller"/> class.
    /// </summary>
    /// <param name="http">Builds the HTTP clients, which sign requests that name a connection.</param>
    /// <param name="time">The clock, for the rekey overlap.</param>
    public PeerCaller(IHttpClientFactory http, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(time);
        _http = http;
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
    /// <returns>The answer. The caller disposes it.</returns>
    /// <exception cref="InvalidOperationException">The entry has no accepted identity.</exception>
    public async Task<HttpResponseMessage> SendAsync(SourceServer server, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrEmpty(path);
        var keys = ConfigConnectionDirectory.KeysOf(server, _time.GetUtcNow().UtcDateTime)
            ?? throw new InvalidOperationException("The server is not connected.");
        using var request = new HttpRequestMessage(method, new Uri(server.Url.TrimEnd('/') + path));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        request.Options.Set(ZooidSigningHandler.Connection, keys);
        var client = _http.CreateClient(server.AllowPrivateNetwork ? SourceServerClient.HttpClientName : SourceServerClient.PublicHttpClientName);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }
}
