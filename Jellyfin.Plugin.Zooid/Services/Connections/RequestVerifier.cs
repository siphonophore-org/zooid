using System;
using System.Net;
using Jellyfin.Plugin.Zooid.Services;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Checks a request another server signed: that it is addressed here, from an accepted connection, unchanged, fresh, not a repeat,
/// and from inside the connection's address lock. A call that ends the caller's connection skips only the turned off and address
/// lock checks. The lock is checked last, so only a call that proves it comes from the connection is recorded with its address.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class RequestVerifier
{
    /// <summary>The status for a clock too far off, whose answer carries this server's signed time.</summary>
    public const int ClockOff = 412;

    private readonly IdentityStore _identity;
    private readonly IConnectionDirectory _connections;
    private readonly PairKeyCache _keys;
    private readonly NonceCache _nonces;
    private readonly AddressLock _lock;
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestVerifier"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="connections">The connections this server holds.</param>
    /// <param name="keys">Each connection's keys.</param>
    /// <param name="nonces">The nonces already used.</param>
    /// <param name="addressLock">Checks each connection's address lock and records where it called from.</param>
    /// <param name="time">The clock.</param>
    public RequestVerifier(IdentityStore identity, IConnectionDirectory connections, PairKeyCache keys, NonceCache nonces, AddressLock addressLock, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(nonces);
        ArgumentNullException.ThrowIfNull(addressLock);
        ArgumentNullException.ThrowIfNull(time);
        _identity = identity;
        _connections = connections;
        _keys = keys;
        _nonces = nonces;
        _lock = addressLock;
        _time = time;
    }

    /// <summary>
    /// Checks one request.
    /// </summary>
    /// <param name="parts">The request's signed parts, as received.</param>
    /// <param name="signature">The signature header.</param>
    /// <param name="remote">The address the request came from, or null when unknown.</param>
    /// <param name="endsConnection">Whether the route only ends the caller's connection, so a turned off or address locked caller still passes.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The outcome.</returns>
    public async Task<RequestCheck> CheckAsync(SignedRequestParts parts, string? signature, IPAddress? remote, bool endsConnection = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (!ServerIds.WellFormed(parts.From) || string.IsNullOrEmpty(parts.Nonce) || parts.Nonce.Length > 64)
        {
            return RequestCheck.Refuse(403, "the request is not signed");
        }

        if (!string.Equals(parts.To, _identity.ServerId(), StringComparison.Ordinal))
        {
            return RequestCheck.Refuse(403, "the request is addressed to another server");
        }

        if (_connections.IsBlocked(parts.From))
        {
            return RequestCheck.Refuse(403, "the sender is blocked");
        }

        var connection = _connections.Find(parts.From);
        if (connection is null || !connection.Accepted)
        {
            return RequestCheck.Refuse(403, "the sender is not an accepted connection");
        }

        // A caller ending its own connection must reach this server even when it is turned off or locked out here.
        if (!connection.Enabled && !endsConnection)
        {
            return RequestCheck.Refuse(403, "the connection is turned off");
        }

        if (!SignatureHolds(connection, parts, signature))
        {
            return RequestCheck.Refuse(403, "the signature does not match");
        }

        if (!ClockOffsets.WithinWindow(parts.UnixTime, _time.GetUtcNow().ToUnixTimeSeconds()))
        {
            return RequestCheck.Refuse(ClockOff, "the sender's clock is too far from this server's");
        }

        if (!_nonces.TryUse(parts.From, parts.Nonce))
        {
            return RequestCheck.Refuse(403, "the request was already used");
        }

        var refused = !endsConnection && !await _lock.AllowsAsync(connection, remote, cancellationToken).ConfigureAwait(false);
        _lock.Note(connection.ServerId, remote, refused);
        if (refused)
        {
            return RequestCheck.Refuse(403, "the request came from an address the connection is locked against");
        }

        return RequestCheck.Pass(connection);
    }

    private bool SignatureHolds(ConnectionKeys connection, SignedRequestParts parts, string? signature)
    {
        var key = _keys.Get(connection.ServerId, connection.ExchangePublicKey, PairKeys.Requests);
        return key is not null && RequestSignature.Verify(key, RequestSignature.CanonicalRequest(parts), signature);
    }
}
