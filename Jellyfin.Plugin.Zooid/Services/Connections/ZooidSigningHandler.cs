using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Signs each request that names a connection with the pair key, and learns the other server's clock from its signed answers.
/// A request whose clock was too far off is signed again in the other server's time and sent once more.
/// </summary>
public sealed class ZooidSigningHandler : DelegatingHandler
{
    /// <summary>The request option that names the connection a request goes to.</summary>
    public static readonly HttpRequestOptionsKey<ConnectionKeys> Connection = new("Zooid.Connection");

    private readonly Func<RequestSigner> _signer;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidSigningHandler"/> class.
    /// </summary>
    /// <param name="signer">Gives the signer, which needs this server's identity.</param>
    public ZooidSigningHandler(Func<RequestSigner> signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        _signer = signer;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Options.TryGetValue(Connection, out var connection))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var signer = _signer();
        var body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (request.Content is not null)
        {
            var replaced = new ByteArrayContent(body);
            foreach (var header in request.Content.Headers)
            {
                replaced.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            request.Content = replaced;
        }

        var nonce = signer.Sign(request, connection, body);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode == RequestVerifier.ClockOff && signer.LearnClock(response, connection, nonce))
        {
            response.Dispose();
            nonce = signer.Sign(request, connection, body);
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        signer.LearnFromAnswer(response, connection);
        return await CheckedAsync(signer, response, connection, nonce, cancellationToken).ConfigureAwait(false);
    }

    // A signed answer is checked before anyone reads it. A file stream comes unsigned, and its pieces are checked instead.
    private static async Task<HttpResponseMessage> CheckedAsync(RequestSigner signer, HttpResponseMessage response, ConnectionKeys connection, string nonce, CancellationToken cancellationToken)
    {
        if (!response.Headers.Contains(RequestSignature.SignatureHeader))
        {
            var streamed = response.Content.Headers.ContentType?.MediaType is { } type && !type.Contains("json", StringComparison.OrdinalIgnoreCase);
            if (response.IsSuccessStatusCode && !streamed && response.Content.Headers.ContentLength is not 0)
            {
                response.Dispose();
                throw new HttpRequestException("The connected server's answer was not signed.");
            }

            return response;
        }

        await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (!signer.VerifyAnswer(response, connection, nonce, bytes))
        {
            response.Dispose();
            throw new HttpRequestException("The connected server's answer did not match its signature.");
        }

        return response;
    }
}
