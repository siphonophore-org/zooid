using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// An address lock entry must read as an address, a range, or a host name, and nothing else.
/// </summary>
public class AddressLockEntryTests
{
    /// <summary>
    /// Addresses and ranges of both families read as ranges.
    /// True: an address or a range locks to exactly what it names.
    /// False: a valid address would never match.
    /// </summary>
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7", true)]
    [InlineData("203.0.113.0/24", "203.0.113.200", true)]
    [InlineData("203.0.113.0/24", "198.51.100.1", false)]
    [InlineData("2001:db8::1", "2001:db8::1", true)]
    [InlineData("2001:db8::/32", "2001:db8:5::9", true)]
    [InlineData(" 203.0.113.7 ", "203.0.113.7", true)]
    public void TryRange_AddressOrRange_Covers(string entry, string address, bool covers)
    {
        Assert.True(AddressLockEntry.TryRange(entry, out var network));
        Assert.Equal(covers, network.Contains(System.Net.IPAddress.Parse(address)));
    }

    /// <summary>
    /// Host names read as host names, lowercased and without a closing dot.
    /// True: a lock can name a server by its DNS name.
    /// False: kelp.family style entries would be refused or never match.
    /// </summary>
    [Theory]
    [InlineData("kelp.family", "kelp.family")]
    [InlineData("Kelp.Family.", "kelp.family")]
    [InlineData("nas", "nas")]
    [InlineData("home-1.example.com", "home-1.example.com")]
    public void TryHost_HostName_Read(string entry, string expected)
    {
        Assert.True(AddressLockEntry.TryHost(entry, out var host));
        Assert.Equal(expected, host);
        Assert.True(AddressLockEntry.Valid(entry));
    }

    /// <summary>
    /// A URL, a port, a path, a bad label, or a mistyped address is neither a host name nor a range.
    /// True: the page refuses an entry the lock could never match.
    /// False: a typo would silently lock a connection out.
    /// </summary>
    [Theory]
    [InlineData("https://kelp.family")]
    [InlineData("kelp.family:8096")]
    [InlineData("kelp.family/web")]
    [InlineData("-kelp.family")]
    [InlineData("kelp..family")]
    [InlineData("203.0.113.300")]
    [InlineData("203.0.113.0/40")]
    [InlineData("")]
    [InlineData(" ")]
    public void Valid_NotAddressRangeOrHost_False(string entry)
    {
        Assert.False(AddressLockEntry.Valid(entry));
        Assert.False(AddressLockEntry.TryHost(entry, out _));
    }

    /// <summary>
    /// An address never reads as a host name.
    /// True: an address is matched directly, never looked up.
    /// False: an address would wait on DNS.
    /// </summary>
    [Fact]
    public void TryHost_Address_False()
    {
        Assert.False(AddressLockEntry.TryHost("203.0.113.7", out _));
    }
}
