using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The address lock must allow a connection only from the addresses, ranges, and host names it lists, and remember where it called from.
/// </summary>
public class AddressLockTests
{
    private const string ServerId = "abcdefghijklmnopqrstuvwxyz234567";

    private readonly ManualTimeProvider _clock = new();
    private readonly Dictionary<string, IPAddress[]> _dns = new(StringComparer.Ordinal);
    private int _lookups;

    /// <summary>
    /// An empty lock allows any address, and a lock refuses a call with no address.
    /// True: a connection with no lock works from anywhere, and a lock never passes an unknown caller.
    /// False: an empty lock would refuse everything, or a missing address would slip through.
    /// </summary>
    [Fact]
    public async Task Allows_EmptyLockOrNoAddress()
    {
        var addressLock = Lock();

        Assert.True(await addressLock.AllowsAsync(Keys(), IPAddress.Parse("198.51.100.1"), CancellationToken.None));
        Assert.False(await addressLock.AllowsAsync(Keys("203.0.113.0/24"), null, CancellationToken.None));
    }

    /// <summary>
    /// A range covers its addresses, including one that arrives as an IPv4 mapped IPv6 address.
    /// True: a server behind a dual stack listener still matches its IPv4 range.
    /// False: a lock to an IPv4 range would refuse every call on a dual stack server.
    /// </summary>
    [Fact]
    public async Task Allows_RangeCoversMappedAddress()
    {
        var addressLock = Lock();
        var keys = Keys("203.0.113.0/24");

        Assert.True(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.9").MapToIPv6(), CancellationToken.None));
        Assert.False(await addressLock.AllowsAsync(keys, IPAddress.Parse("198.51.100.1"), CancellationToken.None));
    }

    /// <summary>
    /// A host name allows the addresses it resolves to and nothing else.
    /// True: a lock can name the other server, such as kelp.family.
    /// False: a host name entry would refuse every call.
    /// </summary>
    [Fact]
    public async Task Allows_HostName_MatchesItsAddresses()
    {
        _dns["kelp.family"] = [IPAddress.Parse("203.0.113.7"), IPAddress.Parse("2001:db8::7")];
        var addressLock = Lock();
        var keys = Keys("Kelp.Family");

        Assert.True(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.7"), CancellationToken.None));
        Assert.True(await addressLock.AllowsAsync(keys, IPAddress.Parse("2001:db8::7"), CancellationToken.None));
        Assert.False(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.8"), CancellationToken.None));
        Assert.Equal(1, _lookups);
    }

    /// <summary>
    /// A host name is looked up again once its addresses are stale, and the call that finds them stale uses the old ones.
    /// True: a home server whose address changes is followed within minutes, and no call waits on DNS after the first.
    /// False: an address change would lock the connection out until a restart.
    /// </summary>
    [Fact]
    public async Task Allows_StaleHost_LooksUpAgain()
    {
        _dns["kelp.family"] = [IPAddress.Parse("203.0.113.7")];
        var addressLock = Lock();
        var keys = Keys("kelp.family");
        Assert.True(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.7"), CancellationToken.None));

        _dns["kelp.family"] = [IPAddress.Parse("203.0.113.99")];
        _clock.Advance(AddressLock.Fresh);

        Assert.True(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.7"), CancellationToken.None));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.99"), CancellationToken.None) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.99"), CancellationToken.None));
        Assert.Equal(2, _lookups);
    }

    /// <summary>
    /// A host that cannot be looked up allows nothing, and the next look up waits a minute.
    /// True: a DNS failure refuses calls rather than opening the lock, and DNS is not asked on every call.
    /// False: a failed look up would pass every address, or flood DNS.
    /// </summary>
    [Fact]
    public async Task Allows_FailedLookup_RefusesAndWaits()
    {
        var addressLock = Lock();
        var keys = Keys("gone.example.com");

        Assert.False(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.7"), CancellationToken.None));
        Assert.False(await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.7"), CancellationToken.None));
        Assert.Equal(1, _lookups);

        _clock.Advance(AddressLock.RetryAfterFailure);
        await addressLock.AllowsAsync(keys, IPAddress.Parse("203.0.113.7"), CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _lookups) == 2, TimeSpan.FromSeconds(5)));
    }

    /// <summary>
    /// The last call of each connection is remembered with its address and whether it was refused.
    /// True: the page can show the address to lock to, and that the lock refused it.
    /// False: an admin would have to guess the other server's address.
    /// </summary>
    [Fact]
    public void Note_RemembersLastCaller()
    {
        var addressLock = Lock();
        Assert.Null(addressLock.LastCallerOf(ServerId));

        addressLock.Note(ServerId, IPAddress.Parse("203.0.113.7").MapToIPv6(), refused: true);

        var last = addressLock.LastCallerOf(ServerId);
        Assert.NotNull(last);
        Assert.Equal("203.0.113.7", last!.Address);
        Assert.True(last.Refused);
        Assert.Equal(_clock.GetUtcNow().ToUnixTimeSeconds(), last.CalledUnix);
    }

    private static ConnectionKeys Keys(params string[] addressLock)
        => new(ServerId, "sign", "exchange", "marker", true, true, addressLock);

    private AddressLock Lock() => new(_clock, NullLogger<AddressLock>.Instance, LookUpAsync);

    private Task<IPAddress[]> LookUpAsync(string host, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _lookups);
        return _dns.TryGetValue(host, out var found)
            ? Task.FromResult(found)
            : Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound));
    }
}
