using System;
using System.Net;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Checks a request another server signed: that it is addressed here, from an accepted connection, unchanged, fresh, and not a repeat.
/// A call that ends the caller's connection skips only the turned off and address lock checks.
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
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestVerifier"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="connections">The connections this server holds.</param>
    /// <param name="keys">Each connection's keys.</param>
    /// <param name="nonces">The nonces already used.</param>
    /// <param name="time">The clock.</param>
    public RequestVerifier(IdentityStore identity, IConnectionDirectory connections, PairKeyCache keys, NonceCache nonces, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(nonces);
        ArgumentNullException.ThrowIfNull(time);
        _identity = identity;
        _connections = connections;
        _keys = keys;
        _nonces = nonces;
        _time = time;
    }

    /// <summary>
    /// Checks one request.
    /// </summary>
    /// <param name="parts">The request's signed parts, as received.</param>
    /// <param name="signature">The signature header.</param>
    /// <param name="remote">The address the request came from, or null when unknown.</param>
    /// <param name="endsConnection">Whether the route only ends the caller's connection, so a turned off or address locked caller still passes.</param>
    /// <returns>The outcome.</returns>
    public RequestCheck Check(SignedRequestParts parts, string? signature, IPAddress? remote, bool endsConnection = false)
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

        if (!endsConnection && !AddressAllowed(connection, remote))
        {
            return RequestCheck.Refuse(403, "the request came from an address the connection is locked against");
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

        return RequestCheck.Pass(connection);
    }

    /// <summary>
    /// Checks whether an address is inside a connection's lock.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="remote">The caller's address.</param>
    /// <returns><c>true</c> when the lock is empty or covers the address.</returns>
    public static bool AddressAllowed(ConnectionKeys connection, IPAddress? remote)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.AddressLock.Count == 0)
        {
            return true;
        }

        if (remote is null)
        {
            return false;
        }

        var address = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        foreach (var entry in connection.AddressLock)
        {
            if (IPNetwork.TryParse(entry, out var network) && network.Contains(address))
            {
                return true;
            }

            if (IPAddress.TryParse(entry, out var single) && single.Equals(address))
            {
                return true;
            }
        }

        return false;
    }

    private bool SignatureHolds(ConnectionKeys connection, SignedRequestParts parts, string? signature)
    {
        var key = _keys.Get(connection.ServerId, connection.ExchangePublicKey, PairKeys.Requests);
        return key is not null && RequestSignature.Verify(key, RequestSignature.CanonicalRequest(parts), signature);
    }
}
