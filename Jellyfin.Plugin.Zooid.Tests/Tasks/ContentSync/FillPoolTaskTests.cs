using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// The pool step runs the pool cache only while content sync is on, and hides from the task list as a step of Sync content.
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

    private FillPoolTask Task()
    {
        var clients = new LinkStubClientFactory(_handler);
        var time = new ManualTimeProvider();
        var cache = new LinkCache(_harness.Config, Path.Combine(_harness.TempDir, LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        var allowance = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, time, NullLogger<PoolAllowance>.Instance);
        var filler = new PoolFiller(_harness.Config, clients, cache, allowance, new LinkSessions(), time, NullLogger<PoolFiller>.Instance);
        var runner = new DepotRunner(_harness.Config, _harness.Content, clients, cache, new HoldingsBook(_harness.Config, clients, new VouchCollector(_harness.Config, clients, _harness.Identity, TimeProvider.System, NullLogger<VouchCollector>.Instance), NullLogger<HoldingsBook>.Instance), filler, _harness.Identity, time, NullLogger<DepotRunner>.Instance);
        return new FillPoolTask(_harness.Config, runner);
    }

    /// <summary>
    /// With content sync on the step gathers its source's vouch and reads the connections' holdings, and with it off it asks nobody.
    /// True: the pool runs as part of Sync content and stays quiet while content sync is off.
    /// False: a server with content sync off would still call its connections.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_RunsOnlyWithContentSync(bool on)
    {
        _harness.AddPeer();
        _harness.Config.Configuration.EnableContentSync = on;

        await Task().ExecuteAsync(new TaskProgress(), CancellationToken.None);

        Assert.Equal(on ? 2 : 0, _handler.Requests.Count);
    }

    /// <summary>
    /// The step is hidden, has no schedule of its own, and keeps its key.
    /// True: the pool runs only inside Sync content.
    /// False: a second schedule would fill the pool beside a Copy and slow it.
    /// </summary>
    [Fact]
    public void Properties_HiddenStepWithNoSchedule()
    {
        var task = Task();

        Assert.True(task.IsHidden);
        Assert.Equal("ZooidPool", task.Key);
        Assert.Empty(task.GetDefaultTriggers());
    }
}
