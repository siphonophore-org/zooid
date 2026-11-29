using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Sends a client's request to its server's addresses in turn: Server URL, then each alternative URL, until one answers.
/// Each address goes through the handler chain that fits its private network setting, which guards it at connect time and signs every try again.
/// A request that may have reached the server is moved on only when it is safe to send twice.
/// </summary>
public sealed class UrlFailoverHandler : HttpMessageHandler
{
    private readonly SourceServer _server;
    private readonly UrlChooser _urls;
    private readonly HttpMessageInvoker _private;
    private readonly HttpMessageInvoker _public;

    /// <summary>
    /// Initializes a new instance of the <see cref="UrlFailoverHandler"/> class.
    /// </summary>
    /// <param name="server">The server the client calls.</param>
    /// <param name="urls">Orders the server's addresses.</param>
    /// <param name="privateChain">The handler chain for an address that may be private.</param>
    /// <param name="publicChain">The handler chain for an address that must be public.</param>
    public UrlFailoverHandler(SourceServer server, UrlChooser urls, HttpMessageHandler privateChain, HttpMessageHandler publicChain)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(urls);
        ArgumentNullException.ThrowIfNull(privateChain);
        ArgumentNullException.ThrowIfNull(publicChain);
        _server = server;
        _urls = urls;
        _private = new HttpMessageInvoker(privateChain, disposeHandler: false);
        _public = new HttpMessageInvoker(publicChain, disposeHandler: false);
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var main = _server.Url.TrimEnd('/');
        var asked = request.RequestUri?.AbsoluteUri ?? string.Empty;
        if (!asked.StartsWith(main, StringComparison.OrdinalIgnoreCase))
        {
            return await Chain(_server.AllowPrivateNetwork).SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var rest = asked[main.Length..];
        HttpRequestException? last = null;
        foreach (var (url, allowPrivate) in _urls.Order(_server))
        {
            request.RequestUri = new Uri(url + rest);
            try
            {
                var response = await Chain(allowPrivate).SendAsync(request, cancellationToken).ConfigureAwait(false);
                _urls.Worked(url);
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
                last = new ReasonHttpException(TranslationKeys.ErrorNoAnswerInTime, ex);
                if (!UrlChooser.MayMoveOn(request.Method, connected: true, idempotent: false))
                {
                    throw last;
                }
            }
        }

        throw last ?? new ReasonHttpException(TranslationKeys.ErrorServerNoAddress);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _private.Dispose();
            _public.Dispose();
        }

        base.Dispose(disposing);
    }

    private HttpMessageInvoker Chain(bool allowPrivate) => allowPrivate ? _private : _public;
}
