using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Siphonophore.Stolon;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// Monthly data must count pool fills and serving together, stop at the limit, start again each month, and survive a restart.
/// </summary>
public sealed class PoolAllowanceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zooid-allowance-" + Guid.NewGuid().ToString("N"));
    private readonly FakeConfigManager _config = new();
    private readonly ManualTimeProvider _time = new();

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private PoolAllowance Allowance() => new(Path.Combine(_dir, PoolAllowance.FileName), _config, _time, NullLogger<PoolAllowance>.Instance);

    /// <summary>
    /// Bytes are allowed up to Monthly data, the bytes that pass it still count, and Reached says so.
    /// True: fills and serving stop at the limit the admin set.
    /// False: a metered link would run past its monthly data.
    /// </summary>
    [Fact]
    public void Take_AllowsUpToTheLimit()
    {
        _config.Configuration.MonthlyDataGb = 1;
        var allowance = Allowance();

        Assert.True(allowance.Take((int)(ByteSize.Gigabyte - 10)));
        Assert.False(allowance.Reached());
        Assert.False(allowance.Take(20));
        Assert.True(allowance.Reached());
        Assert.Equal(ByteSize.Gigabyte + 10, allowance.UsedBytes());
    }

    /// <summary>
    /// With no Monthly data every read is allowed and nothing is reached.
    /// True: 0 means no limit, as the setting says.
    /// False: an unset limit would stop every fill.
    /// </summary>
    [Fact]
    public void Take_NoLimit_AllowsAll()
    {
        var allowance = Allowance();

        Assert.True(allowance.Take(int.MaxValue));
        Assert.False(allowance.Reached());
        Assert.Equal(0, allowance.LimitBytes);
    }

    /// <summary>
    /// A new month starts the count again.
    /// True: the limit resets on the 1st.
    /// False: a server that reached its limit once would never fill again.
    /// </summary>
    [Fact]
    public void UsedBytes_StartsAgainEachMonth()
    {
        var allowance = Allowance();
        allowance.Take(500);

        _time.Advance(TimeSpan.FromDays(31));

        Assert.Equal(0, allowance.UsedBytes());
    }

    /// <summary>
    /// A flushed count is read back after a restart in the same month.
    /// True: restarting Jellyfin does not reset the month's data.
    /// False: a restart would hand out a fresh month of data.
    /// </summary>
    [Fact]
    public void Flush_SurvivesARestart()
    {
        var allowance = Allowance();
        allowance.Take(1234);
        allowance.Flush();

        Assert.Equal(1234, Allowance().UsedBytes());
    }
}
