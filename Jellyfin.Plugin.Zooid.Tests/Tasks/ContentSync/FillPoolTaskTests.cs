using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// Fill pool cache runs the pool only on a holder with content sync on, is listed only there, and runs daily by default.
/// Read pool holdings runs on every server as a hidden step of Sync content.
/// </summary>
public sealed class FillPoolTaskTests : IDisposable
{
    private readonly ControllerTestHarness _harness = new();
    private readonly PoolSourceHandler _handler = new(new byte[10]);

    /// <inheritdoc />
    public void Dispose()
    {
        _handler.Dispose();
        _harness.Dispose();
    }

    private DepotRunner Runner()
    {
        var clients = new LinkStubClientFactory(_handler);
        var time = new ManualTimeProvider();
        var cache = new LinkCache(_harness.Config, Path.Combine(_harness.TempDir, LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        var allowance = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, time, NullLogger<PoolAllowance>.Instance);
        var filler = new PoolFiller(_harness.Config, clients, cache, allowance, new LinkSessions(), time, NullLogger<PoolFiller>.Instance);
        return new DepotRunner(_harness.Config, _harness.Content, clients, cache, new HoldingsBook(_harness.Config, clients, new VouchCollector(_harness.Config, clients, _harness.Identity, TimeProvider.System, NullLogger<VouchCollector>.Instance), NullLogger<HoldingsBook>.Instance), filler, _harness.Identity, time, NullLogger<DepotRunner>.Instance);
    }

    private void Holder(bool contentSync, bool share)
    {
        var config = _harness.Config.Configuration;
        config.EnableContentSync = contentSync;
        config.LinkCacheSizing = LinkCacheSizing.Fixed;
        config.LinkCacheSizeGb = 1;
        config.PoolSharePercent = share ? 50 : 0;
    }

    /// <summary>
    /// The task asks its connections only on a holder with content sync on.
    /// True: a server that holds nothing never runs a pool fill.
    /// False: a server with no pool share, or content sync off, would still call its connections on a schedule.
    /// </summary>
    /// <param name="contentSync">Whether content sync is on.</param>
    /// <param name="share">Whether this server has a pool share.</param>
    /// <param name="asks">Whether the connections are asked.</param>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task ExecuteAsync_RunsOnlyOnAHolder(bool contentSync, bool share, bool asks)
    {
        _harness.AddPeer();
        Holder(contentSync, share);

        await new FillPoolTask(_harness.Config, Runner()).ExecuteAsync(new TaskProgress(), CancellationToken.None);

        Assert.Equal(asks, _handler.Requests.Count > 0);
    }

    /// <summary>
    /// The task is listed only on a holder with content sync on, keeps its key, and runs daily at 6:00.
    /// True: the task list shows Fill pool cache where it does something, on a schedule of its own.
    /// False: every server would list a task that does nothing, or the pool would never fill.
    /// </summary>
    /// <param name="contentSync">Whether content sync is on.</param>
    /// <param name="share">Whether this server has a pool share.</param>
    /// <param name="hidden">Whether the task is hidden.</param>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Properties_ListedOnAHolderAndDaily(bool contentSync, bool share, bool hidden)
    {
        Holder(contentSync, share);

        var task = new FillPoolTask(_harness.Config, Runner());

        Assert.Equal(hidden, task.IsHidden);
        Assert.Equal("ZooidPool", task.Key);
        var trigger = Assert.Single(task.GetDefaultTriggers());
        Assert.Equal((TaskTriggerInfoType.DailyTrigger, TimeSpan.FromHours(6).Ticks), (trigger.Type, trigger.TimeOfDayTicks));
    }

    /// <summary>
    /// Read pool holdings asks the connections, fills nothing, and is a hidden step with no schedule.
    /// True: Sync content keeps holdings fresh on every server, and fills wait for Fill pool cache.
    /// False: a linking server would not find its holders, or Sync content would fill past Files per run and Size per run.
    /// </summary>
    [Fact]
    public async Task ReadHoldings_AsksAndFillsNothing()
    {
        _harness.AddPeer();
        Holder(true, true);
        var task = new ReadHoldingsTask(Runner());

        await task.ExecuteAsync(new TaskProgress(), CancellationToken.None);

        Assert.NotEmpty(_handler.Requests);
        Assert.DoesNotContain(_handler.Requests, r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal));
        Assert.True(task.IsHidden);
        Assert.Equal("ZooidHoldings", task.Key);
        Assert.Empty(task.GetDefaultTriggers());
    }
}
