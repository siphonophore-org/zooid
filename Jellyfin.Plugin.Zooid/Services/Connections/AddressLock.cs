using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Decides whether a connection may call from an address, by the addresses, ranges, and host names in its address lock.
/// It remembers where each connection last called from, so the page can show the address to lock to.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class AddressLock
{
    /// <summary>How long a host name's addresses are used before they are looked up again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    /// <summary>How long after a failed look up the next one runs.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1);

    /// <summary>How long a call waits for the first look up of a host name before it is refused.</summary>
    public static readonly TimeSpan FirstLookupWait = TimeSpan.FromSeconds(2);

    /// <summary>How often the same refused address of a connection is logged.</summary>
    public static readonly TimeSpan WarnEvery = TimeSpan.FromHours(1);

    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, HostEntry> _hosts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, LastCaller> _callers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _warned = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly ILogger<AddressLock> _logger;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _lookup;

    /// <summary>
    /// Initializes a new instance of the <see cref="AddressLock"/> class that looks host names up in DNS.
    /// </summary>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    public AddressLock(TimeProvider time, ILogger<AddressLock> logger)
        : this(time, logger, Dns.GetHostAddressesAsync)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AddressLock"/> class.
    /// </summary>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="lookup">Looks a host name up, such as in DNS.</param>
    public AddressLock(TimeProvider time, ILogger<AddressLock> logger, Func<string, CancellationToken, Task<IPAddress[]>> lookup)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(lookup);
        _time = time;
        _logger = logger;
        _lookup = lookup;
    }

    /// <summary>
    /// Checks whether a connection may call from an address.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="remote">The caller's address.</param>
    /// <param name="cancellationToken">Stops waiting for a host name's first look up.</param>
    /// <returns><c>true</c> when the lock is empty or an entry covers the address.</returns>
    public async Task<bool> AllowsAsync(ConnectionKeys connection, IPAddress? remote, CancellationToken cancellationToken)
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

        var address = Plain(remote);
        var now = _time.GetUtcNow();
        foreach (var entry in connection.AddressLock)
        {
            if (AddressLockEntry.TryRange(entry, out var network))
            {
                if (network.Contains(address))
                {
                    return true;
                }
            }
            else if (AddressLockEntry.TryHost(entry, out var host) && (await ResolveAsync(host, now, cancellationToken).ConfigureAwait(false)).Contains(address))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Records where a connection called from, and logs a refused address once an hour.
    /// </summary>
    /// <param name="serverId">The connection's server ID.</param>
    /// <param name="remote">The caller's address.</param>
    /// <param name="refused">Whether the address lock refused the call.</param>
    public void Note(string serverId, IPAddress? remote, bool refused)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverId);
        var now = _time.GetUtcNow();
        var address = remote is null ? string.Empty : Plain(remote).ToString();
        _callers[serverId] = new LastCaller(address, now.ToUnixTimeSeconds(), refused);
        if (!refused)
        {
            return;
        }

        var key = serverId + "|" + address;
        if (_warned.TryGetValue(key, out var last) && now - last < WarnEvery)
        {
            return;
        }

        _warned[key] = now;
        _logger.LogWarning("Refused a call from connection {Fingerprint} at {Address}: the address is outside its address lock", ServerIds.Fingerprint(serverId), address);
    }

    /// <summary>
    /// Gets where a connection last made a signed call from since the server started.
    /// </summary>
    /// <param name="serverId">The connection's server ID.</param>
    /// <returns>The last call, or null when it has not called.</returns>
    public LastCaller? LastCallerOf(string serverId)
        => _callers.TryGetValue(serverId ?? string.Empty, out var caller) ? caller : null;

    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>
    /// Gets a host name's addresses, starting a look up when they are stale. Only a host never looked up waits for it.
    /// </summary>
    private async Task<IPAddress[]> ResolveAsync(string host, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var entry = _hosts.GetOrAdd(host, _ => new HostEntry());
        Task? pending;
        lock (entry)
        {
            if (entry.Lookup is null && now >= entry.NextLookup)
            {
                entry.Lookup = Task.Run(() => LookUpAsync(host, entry), CancellationToken.None);
            }

            if (entry.Addresses.Length > 0 || entry.Lookup is null || entry.Looked)
            {
                return entry.Addresses;
            }

            pending = entry.Lookup;
        }

        try
        {
            await pending.WaitAsync(FirstLookupWait, cancellationToken).ConfigureAwait(false);
        }
        // A look up slower than this goes on, and the next call reads its answer.
        catch (TimeoutException)
        {
        }

        lock (entry)
        {
            return entry.Addresses;
        }
    }

    private async Task LookUpAsync(string host, HostEntry entry)
    {
        IPAddress[]? found = null;
        try
        {
            using var timeout = new CancellationTokenSource(LookupTimeout);
            found = await _lookup(host, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            _logger.LogDebug(ex, "Could not look up {Host} for an address lock", host);
        }

        var now = _time.GetUtcNow();
        lock (entry)
        {
            if (found is not null)
            {
                entry.Addresses = found.Select(Plain).ToArray();
            }

            entry.Looked = true;
            entry.NextLookup = now + (found is null ? RetryAfterFailure : Fresh);
            entry.Lookup = null;
        }
    }

    /// <summary>
    /// One host name's addresses and its look up.
    /// </summary>
    private sealed class HostEntry
    {
        public IPAddress[] Addresses { get; set; } = [];

        public bool Looked { get; set; }

        public DateTimeOffset NextLookup { get; set; }

        public Task? Lookup { get; set; }
    }
}
