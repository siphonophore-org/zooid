using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The Storage tool's pool routes report the pool cache's state and list its titles, best first, with why each is held.
/// </summary>
public sealed class ConfigurationControllerPoolTests : IDisposable
{
    private readonly ControllerTestHarness _harness = new();
    private readonly LinkCache _cache;
    private readonly PoolAllowance _allowance;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationControllerPoolTests"/> class, with a source and an online pool of two titles.
    /// </summary>
    public ConfigurationControllerPoolTests()
    {
        var source = _harness.AddPeer();
        source.Name = "Den";
        var config = _harness.Config.Configuration;
        config.LinkCacheSizing = LinkCacheSizing.Fixed;
        config.LinkCacheSizeGb = 1;
        config.PoolSharePercent = 25;
        config.MonthlyDataGb = 2;
        _cache = new LinkCache(_harness.Config, Path.Combine(_harness.TempDir, "cache", LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        config.PoolMarker = _cache.Pool()!.SetUp();
        Put("1-a", ControllerTestHarness.PeerId + "|/films/Arrival (2016)", 0.4, PoolReason.New, 10);
        Put("2-b", ControllerTestHarness.PeerId + "|/shows/Bluey", 0.8, PoolReason.Watching, 20);
        Put("3-c", ControllerTestHarness.PeerId + "|/shows/Bluey", 0.8, PoolReason.Watching, 30);
        _allowance = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, new ManualTimeProvider(), NullLogger<PoolAllowance>.Instance);
        _allowance.Take(1000);
    }

    /// <inheritdoc />
    public void Dispose() => _harness.Dispose();

    private void Put(string fileId, string title, double score, PoolReason reason, int size)
    {
        var pool = _cache.Pool()!;
        File.WriteAllBytes(pool.PartPathFor(fileId), new byte[size]);
        Assert.True(pool.Complete(new PoolEntry { FileId = fileId, TitleId = title, FromServerId = ControllerTestHarness.PeerId, Size = size, Extension = ".mkv", FilledUtc = DateTime.UtcNow, Score = score, Reason = reason }));
    }

    /// <summary>
    /// The state says the pool is on and online, what it holds of its share, its titles, and this month's data.
    /// True: the Storage tool shows the pool beside the link cache.
    /// False: the page would show a pool that is off, or the wrong use.
    /// </summary>
    [Fact]
    public void GetPoolCache_ReportsTheState()
    {
        var summary = _harness.Configuration().GetPoolCache(_cache, _allowance).Value!;

        Assert.True(summary.Enabled);
        Assert.True(summary.Online);
        Assert.Equal(60, summary.UsedBytes);
        Assert.Equal(256L * 1024 * 1024, summary.LimitBytes);
        Assert.Equal(2, summary.Titles);
        Assert.Equal(1000, summary.MonthUsedBytes);
        Assert.Equal(2L * 1024 * 1024 * 1024, summary.MonthLimitBytes);

        _harness.Config.Configuration.PoolSharePercent = 0;
        Assert.False(_harness.Configuration().GetPoolCache(_cache, _allowance).Value!.Enabled);
    }

    /// <summary>
    /// The titles come best scored first, one row per title with its name, source, reason, and size, and narrow by reason and search.
    /// True: the Pool table says what is held and why.
    /// False: a series would show once per episode, or the filter would not narrow.
    /// </summary>
    [Fact]
    public void GetPoolTitles_ListsTitlesBestFirst()
    {
        var page = _harness.Configuration().GetPoolTitles(_cache).Value!;

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(new[] { "Bluey", "Arrival (2016)" }, page.Items.Select(r => r.Name));
        Assert.Equal(("Den", PoolReason.Watching, 50L), (page.Items[0].Source, page.Items[0].Reason, page.Items[0].Bytes));
        Assert.Equal(new[] { "Arrival (2016)" }, _harness.Configuration().GetPoolTitles(_cache, filter: "New").Value!.Items.Select(r => r.Name));
        Assert.Equal(new[] { "Bluey" }, _harness.Configuration().GetPoolTitles(_cache, search: "blu").Value!.Items.Select(r => r.Name));
        Assert.Single(_harness.Configuration().GetPoolTitles(_cache, skip: 1, take: 1).Value!.Items);
    }

    /// <summary>
    /// The space list holds this server first with its own pool, then each connection with the pool it last answered, or none.
    /// True: the Storage tool shows the room every holder has, beside this server's own.
    /// False: the page could not tell which servers hold titles or how full they are.
    /// </summary>
    [Fact]
    public async Task GetPoolSpace_ThisServerThenEachConnection()
    {
        var depot = _harness.AddPeer(key: "depot");
        depot.Name = "Loft";
        depot.Url = "http://depot:8096";
        depot.Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "DEPOTID", Accepted = true, Role = Jellyfin.Plugin.Zooid.Models.Configuration.ServerRole.Depot };
        var handler = new StubHandler(request => request.RequestUri!.Host == "depot"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new PoolHoldings { PoolBytes = 500, UsedBytes = 120 }), Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var book = new HoldingsBook(_harness.Config, new LinkStubClientFactory(handler), new VouchCollector(_harness.Config, new LinkStubClientFactory(handler), _harness.Identity, TimeProvider.System, NullLogger<VouchCollector>.Instance), NullLogger<HoldingsBook>.Instance);
        await book.RefreshAsync(CancellationToken.None);

        var page = Assert.IsType<Siphonophore.Stolon.PagedResult<PoolSpaceRow>>(_harness.Configuration().GetPoolSpace(_cache, book, _harness.Identity, _harness.Host).Value);

        Assert.Equal(new[] { "This server", "Den", "Loft" }, page.Items.Select(r => r.Name));
        var mine = page.Items[0];
        Assert.True(mine.IsThisServer && mine.HasPool);
        Assert.Equal((60L, _cache.PoolLimitBytes()), (mine.UsedBytes, mine.PoolBytes));
        Assert.False(page.Items[1].HasPool);
        var loft = page.Items[2];
        Assert.True(loft.IsDepot && loft.HasPool);
        Assert.Equal((120L, 500L), (loft.UsedBytes, loft.PoolBytes));
    }
}
