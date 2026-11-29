using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// A run must read every connection's holdings, and on a holder set up the pool, plan with every known depot, drop what
/// the plan drops, and fill only this server's own part.
/// </summary>
public sealed class DepotRunnerTests : IDisposable
{
    private const string ItemId = "11111111111111111111111111111111";

    private readonly ControllerTestHarness _harness = new();
    private readonly PoolSourceHandler _handler = new(new byte[3000]);
    private readonly ManualTimeProvider _time = new();
    private readonly LinkCache _cache;
    private readonly HoldingsBook _holdings;
    private readonly SourceServer _source;

    /// <summary>
    /// Initializes a new instance of the <see cref="DepotRunnerTests"/> class, with one source this server links one film from, and a 1 GB cache.
    /// </summary>
    public DepotRunnerTests()
    {
        var config = _harness.Config.Configuration;
        config.LinkCacheSizing = LinkCacheSizing.Fixed;
        config.LinkCacheSizeGb = 1;
        config.PoolSharePercent = 50;
        _source = _harness.AddPeer();
        _source.LibraryMappings.Add(new LibraryMapping { SourceLibraryId = "lib", SourceRootPath = "/src" });
        _harness.AddContent(ItemId, change: row =>
        {
            row.StorageMode = StorageMode.Link;
            row.SourcePath = "/src/Film/Film.mkv";
            row.SourceSize = _handler.Data.Length;
            row.LocalPath = "/local/Film/Film.strm";
        });
        var clients = new LinkStubClientFactory(_handler);
        _cache = new LinkCache(_harness.Config, Path.Combine(_harness.TempDir, "cache", LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        _holdings = new HoldingsBook(_harness.Config, clients, new VouchCollector(_harness.Config, clients, _harness.Identity, TimeProvider.System, NullLogger<VouchCollector>.Instance), NullLogger<HoldingsBook>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _handler.Dispose();
        _harness.Dispose();
    }

    private string TitleId => ControllerTestHarness.PeerId + "|/src/Film";

    private DepotRunner Runner()
    {
        var clients = new LinkStubClientFactory(_handler);
        var allowance = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, _time, NullLogger<PoolAllowance>.Instance);
        var filler = new PoolFiller(_harness.Config, clients, _cache, allowance, new LinkSessions(), _time, NullLogger<PoolFiller>.Instance, (_, _) => Task.CompletedTask);
        return new DepotRunner(_harness.Config, _harness.Content, clients, _cache, _holdings, filler, _harness.Identity, _time, NullLogger<DepotRunner>.Instance);
    }

    /// <summary>
    /// A holder's first run sets up the pool, saves its marker, and fills the title it links to with why it is held.
    /// True: a server given a pool share starts holding titles on its next Sync content.
    /// False: the pool would never set up, or hold nothing.
    /// </summary>
    [Fact]
    public async Task RunAsync_Holder_SetsUpAndFills()
    {
        var progress = new TaskProgress();

        await Runner().RunAsync(progress, CancellationToken.None);

        Assert.NotEmpty(_harness.Config.Configuration.PoolMarker);
        Assert.Equal(1, _harness.Config.Saves);
        var entry = Assert.Single(_cache.Pool()!.List());
        Assert.Equal((TitleId, ItemId, ControllerTestHarness.PeerId), (entry.TitleId, entry.SourceItemId, entry.FromServerId));
        Assert.True(entry.Score > 0);
        Assert.Equal(100, progress.Values[^1]);
        Assert.Contains(_handler.Requests, r => r.Path == "/Zooid/Content/Plays");
    }

    /// <summary>
    /// While Monthly data is used up, a kept part file of a title this run fills stays, and one of a title it does not fill is deleted.
    /// True: a fill Monthly data cut short picks up next month, and no part waits for a fill that never comes.
    /// False: the kept bytes would be lost each run, or a dropped title's part would sit on the disk for good.
    /// </summary>
    [Fact]
    public async Task RunAsync_DataUsedUp_KeepsOnlyPartsItFills()
    {
        var config = _harness.Config.Configuration;
        config.MonthlyDataGb = 1;
        config.PoolMarker = _cache.Pool()!.SetUp();
        var pool = _cache.Pool()!;
        File.WriteAllBytes(pool.PartPathFor("3000-mine"), new byte[10]);
        File.WriteAllBytes(pool.PartPathFor("9-gone"), new byte[9]);
        pool.KeepPart(new PoolPart { FileId = "3000-mine", TitleId = TitleId, Validator = "\"v1\"" });
        pool.KeepPart(new PoolPart { FileId = "9-gone", TitleId = "X|/gone", Validator = "\"v1\"" });
        var used = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, _time, NullLogger<PoolAllowance>.Instance);
        used.Take(int.MaxValue);
        used.Flush();

        await Runner().RunAsync(new TaskProgress(), CancellationToken.None);

        Assert.Equal(new[] { "3000-mine" }, pool.KeptParts().Select(k => k.FileId));
        Assert.True(File.Exists(pool.PartPathFor("3000-mine")));
        Assert.False(File.Exists(pool.PartPathFor("9-gone")));
        Assert.Empty(pool.List());
    }

    /// <summary>
    /// A server with no pool share still reads every connection's holdings, and keeps no pool.
    /// True: a linking server knows its holders for stand-ins without holding anything itself.
    /// False: holders would never stand in, or a server would fill a pool nobody gave it.
    /// </summary>
    [Fact]
    public async Task RunAsync_NoShare_OnlyReadsHoldings()
    {
        _harness.Config.Configuration.PoolSharePercent = 0;

        await Runner().RunAsync(new TaskProgress(), CancellationToken.None);

        Assert.Contains(_handler.Requests, r => r.Path == Jellyfin.Plugin.Zooid.Services.Clients.SourceServerClient.HoldingsPath);
        Assert.DoesNotContain(_handler.Requests, r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal));
        Assert.Empty(_harness.Config.Configuration.PoolMarker);
    }

    /// <summary>
    /// With its drive missing, the pool neither fills nor drops.
    /// True: an unplugged drive reads Storage offline and the plan waits for it.
    /// False: a run would fill onto whatever disk is mounted there, or drop everything as gone.
    /// </summary>
    [Fact]
    public async Task RunAsync_StorageOffline_DoesNothing()
    {
        _harness.Config.Configuration.PoolMarker = "a-drive-that-is-gone";

        await Runner().RunAsync(new TaskProgress(), CancellationToken.None);

        Assert.DoesNotContain(_handler.Requests, r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal));
        Assert.False(_cache.Pool()!.IsOnline());
    }

    /// <summary>
    /// A title another known depot already holds is not filled here when one holder is wanted.
    /// True: depots hold different titles, so together they hold more.
    /// False: every depot would fill the same titles.
    /// </summary>
    [Fact]
    public async Task RunAsync_HeldByAnotherDepot_IsNotFilledHere()
    {
        _harness.Config.Configuration.HoldersPerTitle = 1;
        _handler.Holdings = new PoolHoldings { PoolBytes = 1L << 40, Titles = { new HeldTitle { TitleId = TitleId } } };

        await Runner().RunAsync(new TaskProgress(), CancellationToken.None);

        Assert.Empty(_cache.Pool()!.List());
    }

    /// <summary>
    /// A held title this server no longer links to is dropped.
    /// True: a title gone from its source leaves the pool.
    /// False: the pool would fill with titles nobody can play.
    /// </summary>
    [Fact]
    public async Task RunAsync_TitleGone_IsDropped()
    {
        await Runner().RunAsync(new TaskProgress(), CancellationToken.None);
        _harness.Content.Delete(ItemId);

        await Runner().RunAsync(new TaskProgress(), CancellationToken.None);

        Assert.Empty(_cache.Pool()!.List());
    }
}
