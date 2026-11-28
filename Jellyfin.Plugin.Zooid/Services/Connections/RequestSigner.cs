using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Puts the signature headers on a request to a connected server, in that server's clock.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class RequestSigner
{
    private readonly IdentityStore _identity;
    private readonly PairKeyCache _keys;
    private readonly ClockOffsets _clocks;
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestSigner"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="keys">Each connection's keys.</param>
    /// <param name="clocks">Each connection's clock offset.</param>
    /// <param name="time">The clock.</param>
    public RequestSigner(IdentityStore identity, PairKeyCache keys, ClockOffsets clocks, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(clocks);
        ArgumentNullException.ThrowIfNull(time);
        _identity = identity;
        _keys = keys;
        _clocks = clocks;
        _time = time;
    }

    /// <summary>
    /// Signs a request, replacing any signature headers it already has.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="connection">The connection it goes to.</param>
    /// <param name="body">The body bytes, empty for none.</param>
    /// <returns>The nonce it was signed with.</returns>
    public string Sign(HttpRequestMessage request, ConnectionKeys connection, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(body);
        var key = _keys.Get(connection.ServerId, connection.ExchangePublicKey, connection.Counter, PairKeys.Requests)
            ?? throw new InvalidOperationException("The connection's key cannot be worked out.");
        var me = _identity.ServerId();
        var nonce = RequestSignature.NewNonce();
        var time = _clocks.TheirTime(connection.ServerId, _time.GetUtcNow().ToUnixTimeSeconds());
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no address.");
        var range = request.Headers.Range?.ToString();
        var parts = new SignedRequestParts(request.Method.Method, uri.AbsolutePath, uri.Query, range, RequestSignature.BodyHash(body), me, connection.ServerId, connection.Counter, nonce, time);
        var headers = request.Headers;
        Set(headers, RequestSignature.ProtocolHeader, HintProtocol.ProtocolVersion.ToString(CultureInfo.InvariantCulture));
        Set(headers, RequestSignature.MinProtocolHeader, HintProtocol.MinProtocolVersion.ToString(CultureInfo.InvariantCulture));
        Set(headers, RequestSignature.FromHeader, me);
        Set(headers, RequestSignature.ToHeader, connection.ServerId);
        Set(headers, RequestSignature.CounterHeader, connection.Counter.ToString(CultureInfo.InvariantCulture));
        Set(headers, RequestSignature.NonceHeader, nonce);
        Set(headers, RequestSignature.TimeHeader, time.ToString(CultureInfo.InvariantCulture));
        Set(headers, RequestSignature.SignatureHeader, RequestSignature.Sign(key, RequestSignature.CanonicalRequest(parts)));
        return nonce;
    }

    /// <summary>
    /// Learns the other server's clock from a signed clock answer.
    /// </summary>
    /// <param name="response">The 412 answer.</param>
    /// <param name="connection">The connection it came from.</param>
    /// <param name="nonce">The nonce of the request it answers.</param>
    /// <returns><c>true</c> when the answer was genuine and the offset was learned.</returns>
    public bool LearnClock(HttpResponseMessage response, ConnectionKeys connection, string nonce)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(connection);
        var time = Header(response, RequestSignature.TimeHeader);
        var signature = Header(response, RequestSignature.SignatureHeader);
        if (!long.TryParse(time, NumberStyles.Integer, CultureInfo.InvariantCulture, out var theirs) || signature is null)
        {
            return false;
        }

        var key = _keys.Get(connection.ServerId, connection.ExchangePublicKey, connection.Counter, PairKeys.Requests);
        var answer = new SignedAnswerParts(RequestVerifier.ClockOff, RequestSignature.BodyHash([]), connection.ServerId, _identity.ServerId(), nonce, theirs);
        if (key is null || !RequestSignature.Verify(key, RequestSignature.CanonicalAnswer(answer), signature))
        {
            return false;
        }

        _clocks.Learn(connection.ServerId, theirs, _time.GetUtcNow().ToUnixTimeSeconds());
        return true;
    }

    /// <summary>
    /// Keeps the other server's clock offset fresh from the time on an ordinary answer.
    /// </summary>
    /// <param name="response">The answer.</param>
    /// <param name="connection">The connection it came from.</param>
    public void LearnFromAnswer(HttpResponseMessage response, ConnectionKeys connection)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(connection);
        if (response.IsSuccessStatusCode && response.Headers.Date is { } date)
        {
            var theirs = date.ToUnixTimeSeconds();
            var ours = _time.GetUtcNow().ToUnixTimeSeconds();
            if (Math.Abs(theirs - ours - _clocks.Offset(connection.ServerId)) > 30)
            {
                _clocks.Learn(connection.ServerId, theirs, ours);
            }
        }
    }

    /// <summary>
    /// Checks a signed answer: it names this request, comes from the connection, and its body is unchanged.
    /// </summary>
    /// <param name="response">The answer, with its body buffered.</param>
    /// <param name="connection">The connection it came from.</param>
    /// <param name="nonce">The nonce of the request it answers.</param>
    /// <param name="body">The answer's body.</param>
    /// <returns><c>true</c> when the signature holds.</returns>
    public bool VerifyAnswer(HttpResponseMessage response, ConnectionKeys connection, string nonce, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(body);
        var time = Header(response, RequestSignature.TimeHeader);
        var signature = Header(response, RequestSignature.SignatureHeader);
        if (!long.TryParse(time, NumberStyles.Integer, CultureInfo.InvariantCulture, out var theirs) || signature is null)
        {
            return false;
        }

        var key = _keys.Get(connection.ServerId, connection.ExchangePublicKey, connection.Counter, PairKeys.Requests);
        var answer = new SignedAnswerParts((int)response.StatusCode, RequestSignature.BodyHash(body), connection.ServerId, _identity.ServerId(), nonce, theirs);
        return key is not null && RequestSignature.Verify(key, RequestSignature.CanonicalAnswer(answer), signature);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static void Set(System.Net.Http.Headers.HttpRequestHeaders headers, string name, string value)
    {
        headers.Remove(name);
        headers.TryAddWithoutValidation(name, value);
    }
}
