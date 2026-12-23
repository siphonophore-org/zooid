using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// Checks the signature of a peer request before the route runs, and tells the route which connection sent it.
/// Every refusal answers the same 403, so a caller learns nothing about why. A clock too far off answers 412 with this server's signed time.
/// </summary>
public sealed class ZooidSignedFilter : IAsyncResourceFilter
{
    /// <summary>The key under <see cref="HttpContext.Items"/> that holds the sending connection.</summary>
    public const string ConnectionItem = "Zooid.Connection";

    /// <summary>The largest signed body this server reads.</summary>
    public const int MaxBodyBytes = 16 * 1024 * 1024;

    private readonly RequestVerifier _verifier;
    private readonly IdentityStore _identity;
    private readonly PairKeyCache _keys;
    private readonly IConnectionDirectory _connections;
    private readonly TimeProvider _time;
    private readonly ILogger<ZooidSignedFilter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidSignedFilter"/> class.
    /// </summary>
    /// <param name="verifier">Checks requests.</param>
    /// <param name="identity">This server's identity, to sign a clock answer.</param>
    /// <param name="keys">The connection's keys, to sign a clock answer.</param>
    /// <param name="connections">Finds the connection a clock answer goes to.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes refusals.</param>
    public ZooidSignedFilter(RequestVerifier verifier, IdentityStore identity, PairKeyCache keys, IConnectionDirectory connections, TimeProvider time, ILogger<ZooidSignedFilter> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        _connections = connections;
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _verifier = verifier;
        _identity = identity;
        _keys = keys;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Gets the connection that sent a checked request.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns>The connection, or null when the request was not checked.</returns>
    public static ConnectionKeys? ConnectionOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.TryGetValue(ConnectionItem, out var value) ? value as ConnectionKeys : null;
    }

    /// <inheritdoc />
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var request = http.Request;

        if (request.ContentLength > MaxBodyBytes)
        {
            context.Result = new StatusCodeResult(413);
            return;
        }

        request.EnableBuffering();
        byte[] body;
        using (var buffer = new MemoryStream())
        {
            await request.Body.CopyToAsync(buffer, http.RequestAborted).ConfigureAwait(false);
            if (buffer.Length > MaxBodyBytes)
            {
                context.Result = new StatusCodeResult(413);
                return;
            }

            body = buffer.ToArray();
        }

        request.Body.Position = 0;
        var headers = request.Headers;
        var parts = new SignedRequestParts(
            request.Method,
            request.PathBase.Add(request.Path).Value ?? string.Empty,
            request.QueryString.Value,
            headers.Range.FirstOrDefault(),
            RequestSignature.BodyHash(body),
            headers[RequestSignature.FromHeader].FirstOrDefault() ?? string.Empty,
            headers[RequestSignature.ToHeader].FirstOrDefault() ?? string.Empty,
            headers[RequestSignature.NonceHeader].FirstOrDefault() ?? string.Empty,
            ReadLong(headers[RequestSignature.TimeHeader].FirstOrDefault()));

        var endsConnection = context.ActionDescriptor.EndpointMetadata.OfType<ZooidEndsConnectionAttribute>().Any();
        var check = await _verifier.CheckAsync(parts, headers[RequestSignature.SignatureHeader].FirstOrDefault(), http.Connection.RemoteIpAddress, endsConnection, http.RequestAborted).ConfigureAwait(false);
        if (check.Status == RequestVerifier.ClockOff)
        {
            AnswerClock(http, parts);
            context.Result = new StatusCodeResult(RequestVerifier.ClockOff);
            return;
        }

        if (!check.Passed)
        {
            _logger.LogDebug("Refused a peer request to {Path}: {Reason}", FormatUtilities.SanitizeForLog(parts.Path), check.Reason);
            context.Result = new StatusCodeResult(403);
            return;
        }

        http.Items[ConnectionItem] = check.Connection;
        if (context.ActionDescriptor.EndpointMetadata.OfType<ZooidStreamAttribute>().Any())
        {
            await next().ConfigureAwait(false);
            return;
        }

        // The answer is held until whole, and its key read first, so a route that ends the connection still signs it.
        var key = KeyFor(parts.From);
        var original = http.Response.Body;
        using var held = new MemoryStream();
        http.Response.Body = held;
        try
        {
            var executed = await next().ConfigureAwait(false);
            if (executed.Exception is not null && !executed.ExceptionHandled)
            {
                // The error answer is written later, outside this filter, so it goes unsigned instead of under a signature for another status.
                return;
            }

            SignAnswer(http, parts, key, held.ToArray());
            http.Response.ContentLength = held.Length;
            held.Position = 0;
            http.Response.Body = original;
            await held.CopyToAsync(original, http.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            http.Response.Body = original;
        }
    }

    private void SignAnswer(HttpContext http, SignedRequestParts parts, byte[]? key, byte[] body)
    {
        if (key is null)
        {
            return;
        }

        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        var me = _identity.ServerId();
        var answer = new SignedAnswerParts(http.Response.StatusCode, RequestSignature.BodyHash(body), me, parts.From, parts.Nonce, now);
        http.Response.Headers[RequestSignature.TimeHeader] = now.ToString(CultureInfo.InvariantCulture);
        http.Response.Headers[RequestSignature.FromHeader] = me;
        http.Response.Headers[RequestSignature.SignatureHeader] = RequestSignature.Sign(key, RequestSignature.CanonicalAnswer(answer));
    }

    // A clock answer is signed, so a stranger cannot push a wrong time on a server.
    private void AnswerClock(HttpContext http, SignedRequestParts parts)
    {
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        var me = _identity.ServerId();
        var key = KeyFor(parts.From);
        http.Response.Headers[RequestSignature.TimeHeader] = now.ToString(CultureInfo.InvariantCulture);
        http.Response.Headers[RequestSignature.FromHeader] = me;
        if (key is not null)
        {
            var answer = new SignedAnswerParts(RequestVerifier.ClockOff, RequestSignature.BodyHash([]), me, parts.From, parts.Nonce, now);
            http.Response.Headers[RequestSignature.SignatureHeader] = RequestSignature.Sign(key, RequestSignature.CanonicalAnswer(answer));
        }
    }

    private byte[]? KeyFor(string serverId)
    {
        var connection = _connections.Find(serverId);
        return connection is null || !connection.Accepted ? null : _keys.Get(connection.ServerId, connection.ExchangePublicKey, PairKeys.Requests);
    }


    private static long ReadLong(string? value) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
}
