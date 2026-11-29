using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Siphonophore.Stolon;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The depot routes answer only accepted connections that are on, report the pool cache as it is, name a source's titles
/// only when that source vouches for the caller, and serve a pool file with ranges and a validator, counted against
/// Monthly data and the connection's stream limits here.
/// </summary>
public sealed class ZooidDepotControllerTests : IDisposable
{
    private const string FileId = "5-abc";

    private readonly ControllerTestHarness _harness = new();
    private readonly ManualTimeProvider _time = new();
    private readonly LinkSessions _sessions = new();
    private readonly LinkCache _cache;
    private readonly PoolAllowance _allowance;
    private readonly SourceServer _peer;
    private readonly ServerIdentity _source = TestIdentity.Create().Get();
    private readonly string _sourceId;
    private readonly SourceVouches _vouches;
    private Func<HttpResponseMessage> _vouch = () => ControllerTestHarness.Json("{\"Connected\":true}");

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidDepotControllerTests"/> class, with a connected peer and an online pool that holds one file.
    /// </summary>
    public ZooidDepotControllerTests()
    {
        _peer = _harness.AddPeer();
        _peer.ReaderRating = ReaderRating.High;
        var source = PublicIdentity.Of(_source);
        _sourceId = source.ServerId;
        _harness.Config.Configuration.Servers.Add(new SourceServer { Key = "source", Name = "Source", Url = "http://127.0.0.1:8097", Identity = new ConnectionIdentity { ServerId = source.ServerId, SigningPublicKey = source.SigningPublicKey, Accepted = true } });
        var config = _harness.Config.Configuration;
        config.LinkCacheSizing = LinkCacheSizing.Fixed;
        config.LinkCacheSizeGb = 1;
        config.PoolSharePercent = 50;
        _cache = new LinkCache(_harness.Config, Path.Combine(_harness.TempDir, "cache", LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        config.PoolMarker = _cache.Pool()!.SetUp();
        var pool = _cache.Pool()!;
        File.WriteAllBytes(pool.PartPathFor(FileId), new byte[] { 1, 2, 3, 4, 5 });
        Assert.True(pool.Complete(new PoolEntry { FileId = FileId, TitleId = "SRC|/films/A", FromServerId = _sourceId, SourceItemId = "item1", Size = 5, Extension = ".mkv", FilledUtc = DateTime.UtcNow }));
        _allowance = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, _time, NullLogger<PoolAllowance>.Instance);
        _vouches = new SourceVouches(_harness.Config, _harness.Clients, _time, NullLogger<SourceVouches>.Instance);
        _harness.Peer = request => request.RequestUri!.AbsolutePath == SourceServerClient.VouchPath ? _vouch() : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <inheritdoc />
    public void Dispose() => _harness.Dispose();

    private ZooidDepotController Controller(string? signedBy = ControllerTestHarness.PeerId)
        => _harness.Signed(new ZooidDepotController(_harness.Config, _cache, _allowance, _sessions, _time, _vouches), signedBy);

    private string Permit(string? forServerId = ControllerTestHarness.PeerId, string fileId = FileId)
        => FilePermit.Make(_source, forServerId!, fileId, _time.GetUtcNow());

    private static int Status(IActionResult result) => Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode ?? 200;

    /// <summary>
    /// The holdings name the pool's size, how this server rates the caller, and each title's files by source, item, and File ID.
    /// True: a connection can plan with this holder and stream from it.
    /// False: other depots would plan blind, or a linking server could not match a link to a held file.
    /// </summary>
    [Fact]
    public async Task Holdings_AnswersThePool()
    {
        var holdings = (await Controller().Holdings(_sourceId)).Value!;

        Assert.Equal(512L * 1024 * 1024, holdings.PoolBytes);
        Assert.Equal(ReaderRating.High, holdings.ReaderRating);
        var title = Assert.Single(holdings.Titles);
        Assert.Equal("SRC|/films/A", title.TitleId);
        var file = Assert.Single(title.Files);
        Assert.Equal((_sourceId, "item1", FileId), (file.SourceServerId, file.SourceItemId, file.FileId));
    }

    /// <summary>
    /// A title from a source the caller does not name is left out, with its linkable entry, and the caller's own titles and
    /// titles from a named source that vouches are kept. Only the named source this pool holds from is asked. The pool's size, use, and rating stay whole.
    /// True: a connection learns only what is held from servers it is connected to.
    /// False: every connection would see what the holder keeps from servers it has never met, or a linking server could not find its holder.
    /// </summary>
    [Fact]
    public async Task Holdings_OnlyTitlesFromSharedSources()
    {
        var pool = _cache.Pool()!;
        Fill(pool, "6-own", "PEER|/films/Own", ControllerTestHarness.PeerId, 6);
        Fill(pool, "7-far", "FAR|/films/Far", "FARAWAY", 7);
        pool.SetLinkable(new[] { "SRC|/films/A", "FAR|/films/Far", ControllerTestHarness.PeerId + "|/films/Own", _sourceId + "|/films/B" });

        var unnamed = (await Controller().Holdings()).Value!;
        var named = (await Controller().Holdings(" " + _sourceId + ",,OTHER")).Value!;

        Assert.Equal(new[] { "PEER|/films/Own" }, unnamed.Titles.Select(t => t.TitleId));
        Assert.Equal(new[] { ControllerTestHarness.PeerId + "|/films/Own" }, unnamed.Linkable);
        Assert.Equal(new[] { "PEER|/films/Own", "SRC|/films/A" }, named.Titles.Select(t => t.TitleId));
        Assert.Equal(new[] { ControllerTestHarness.PeerId + "|/films/Own", _sourceId + "|/films/B" }.Order(StringComparer.Ordinal), named.Linkable.Order(StringComparer.Ordinal));
        Assert.Equal((pool.UsedBytes(), 18L), (named.UsedBytes, unnamed.UsedBytes));
        Assert.Equal(unnamed.PoolBytes, named.PoolBytes);
        Assert.Equal(ReaderRating.High, unnamed.ReaderRating);
        Assert.Equal(new[] { SourceServerClient.VouchPath }, _harness.PeerPaths);
    }

    /// <summary>
    /// A named source that says the caller is not its connection, or that cannot be asked, has its titles left out, and the caller's own stay.
    /// True: a caller that names a server it is not connected to learns nothing held from it.
    /// False: any connection could list what the holder keeps from any server by naming its ID.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Holdings_UnvouchedSource_IsLeftOut(HttpStatusCode status)
    {
        var pool = _cache.Pool()!;
        Fill(pool, "6-own", "PEER|/films/Own", ControllerTestHarness.PeerId, 6);
        pool.SetLinkable(new[] { _sourceId + "|/films/A" });
        _vouch = () => status == HttpStatusCode.OK ? ControllerTestHarness.Json("{\"Connected\":false}") : new HttpResponseMessage(status);

        var holdings = (await Controller().Holdings(_sourceId)).Value!;

        Assert.Equal(new[] { "PEER|/films/Own" }, holdings.Titles.Select(t => t.TitleId));
        Assert.Empty(holdings.Linkable);
        Assert.Equal(new[] { SourceServerClient.VouchPath }, _harness.PeerPaths);
    }

    /// <summary>
    /// A named source that is not a connection here, or one turned off here, has its titles left out without being asked.
    /// True: the holder asks only servers it is connected to, and only over a signed call.
    /// False: a caller could make the holder call a server it does not know, or trust one it turned off.
    /// </summary>
    [Fact]
    public async Task Holdings_SourceNotAConnectionHere_IsLeftOutWithoutAsking()
    {
        var pool = _cache.Pool()!;
        Fill(pool, "7-far", "FAR|/films/Far", "FARAWAY", 7);
        _harness.Config.Configuration.Servers.Single(s => s.Key == "source").IsEnabled = false;

        var holdings = (await Controller().Holdings(_sourceId + ",FARAWAY")).Value!;

        Assert.Empty(holdings.Titles);
        Assert.Empty(_harness.PeerPaths);
    }

    private static void Fill(PoolStore pool, string fileId, string titleId, string sourceId, int size)
    {
        File.WriteAllBytes(pool.PartPathFor(fileId), new byte[size]);
        Assert.True(pool.Complete(new PoolEntry { FileId = fileId, TitleId = titleId, FromServerId = sourceId, SourceItemId = fileId, Size = size, Extension = ".mkv", FilledUtc = DateTime.UtcNow }));
    }

    /// <summary>
    /// A caller that is not a connection, or one turned off, is refused, a server with no pool share answers 404, and an offline pool 503.
    /// True: only accepted connections learn what is held, and a missing drive is never read as an empty pool.
    /// False: anyone could list the pool, or a pulled drive would tell others the pool dropped everything.
    /// </summary>
    [Fact]
    public async Task Holdings_RefusesAndReportsState()
    {
        Assert.Equal(403, Status((await Controller(signedBy: null).Holdings()).Result!));
        _peer.IsEnabled = false;
        Assert.Equal(403, Status((await Controller().Holdings()).Result!));
        _peer.IsEnabled = true;

        _harness.Config.Configuration.PoolMarker = "other";
        Assert.Equal(503, Status((await Controller().Holdings()).Result!));

        _harness.Config.Configuration.PoolSharePercent = 0;
        Assert.IsType<NotFoundResult>((await Controller().Holdings()).Result);
    }

    /// <summary>
    /// A held file is served with ranges and a strong validator, its read counts against Monthly data, and it opens a stream under the caller's limits.
    /// True: a linking server can seek in a holder's file, and every byte counts.
    /// False: pool serving would run past Monthly data, or past the connection's stream limit.
    /// </summary>
    [Fact]
    public void PoolFile_ServesWithRangesAndCounts()
    {
        var result = Assert.IsType<FileStreamResult>(Controller().PoolFile(FileId, Permit(), "viewer"));

        Assert.True(result.EnableRangeProcessing);
        Assert.False(result.EntityTag!.IsWeak);
        Assert.IsType<MeteredReadStream>(result.FileStream);
        Assert.Equal(5, result.FileStream.Read(new byte[10], 0, 10));
        Assert.Equal(5, _allowance.UsedBytes());
        Assert.Equal(1, _sessions.CountForPeer(_peer.Key));
        result.FileStream.Dispose();
    }

    /// <summary>
    /// A caller that is not a connection, a read with no viewer, a file not held, Monthly data used up, and a full stream limit are each refused.
    /// True: a pool file is only served within every limit this server sets.
    /// False: a connection could read past its limits or read files the pool does not hold.
    /// </summary>
    [Fact]
    public void PoolFile_RefusesOutsideItsLimits()
    {
        Assert.Equal(403, Status(Controller(signedBy: null).PoolFile(FileId, Permit(), "viewer")));
        Assert.Equal(400, Status(Controller().PoolFile(FileId, Permit(), null)));
        Assert.IsType<NotFoundResult>(Controller().PoolFile("9-nothing", Permit(), "viewer"));

        _peer.LinkMaxStreams = 1;
        using (_sessions.Open(_peer.Key, "someone", Guid.NewGuid()))
        {
            Assert.Equal(429, Status(Controller().PoolFile(FileId, Permit(), "viewer")));
        }

        _harness.Config.Configuration.MonthlyDataGb = 1;
        _allowance.Take(int.MaxValue);
        Assert.Equal(503, Status(Controller().PoolFile(FileId, Permit(), "viewer")));
    }

    /// <summary>
    /// A HEAD answers the file's headers without opening a stream or counting as a read.
    /// True: a player's probe of a holder does not take one of the caller's streams.
    /// False: every HEAD would count against the stream limit and keep the file from being swapped out.
    /// </summary>
    [Fact]
    public void PoolFile_Head_OpensNoStream()
    {
        var controller = Controller();
        controller.Request.Method = "HEAD";

        Assert.IsType<FileStreamResult>(controller.PoolFile(FileId, Permit(), "viewer"));

        Assert.Equal(0, _sessions.CountForPeer(_peer.Key));
        Assert.Null(Assert.Single(_cache.Pool()!.List()).LastReadUtc);
    }

    /// <summary>
    /// A file is served only with a permit its source signed for this caller and this file, before it runs out.
    /// True: a holder never serves a file to a connection its source does not offer it to.
    /// False: any connection could read every file a holder keeps.
    /// </summary>
    [Fact]
    public void PoolFile_WithoutTheSourcesPermit_Refused()
    {
        Assert.Equal(403, Status(Controller().PoolFile(FileId, null, "viewer")));
        Assert.Equal(403, Status(Controller().PoolFile(FileId, Permit(forServerId: "someone-else"), "viewer")));
        Assert.Equal(403, Status(Controller().PoolFile(FileId, Permit(fileId: "6-other"), "viewer")));
        Assert.Equal(403, Status(Controller().PoolFile(FileId, FilePermit.Make(TestIdentity.Create().Get(), ControllerTestHarness.PeerId, FileId, _time.GetUtcNow()), "viewer")));

        var permit = Permit();
        _time.Advance(FilePermit.Lifetime + TimeSpan.FromMinutes(1));
        Assert.Equal(403, Status(Controller().PoolFile(FileId, permit, "viewer")));
    }

    /// <summary>
    /// Every read of one file counts as the same stream, and two files as two.
    /// True: a player's many range requests count once against the limit.
    /// False: each seek would take another stream from the limit.
    /// </summary>
    [Fact]
    public void StreamIdOf_IsStablePerFile()
    {
        Assert.Equal(ZooidDepotController.StreamIdOf(FileId), ZooidDepotController.StreamIdOf(FileId));
        Assert.NotEqual(ZooidDepotController.StreamIdOf(FileId), ZooidDepotController.StreamIdOf("6-def"));
    }

    /// <summary>
    /// The routes skip sign in only for the signature check, sit under Zooid/Depot, and only the file streams unsigned.
    /// True: the depot routes are reachable by a connected server and nobody else.
    /// False: the pool would be open to any caller, or its listing would go out unsigned.
    /// </summary>
    [Fact]
    public void Routes_AreSignedUnderZooidDepot()
    {
        var controller = typeof(ZooidDepotController);

        Assert.NotNull(controller.GetCustomAttribute<ZooidSignedAttribute>());
        Assert.NotNull(controller.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("Zooid/Depot", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.NotNull(ControllerRouteAssert.Route(controller, nameof(ZooidDepotController.PoolFile), "GET,HEAD", "File/{fileId}").GetCustomAttribute<ZooidStreamAttribute>());
        Assert.Null(ControllerRouteAssert.Route(controller, nameof(ZooidDepotController.Holdings), "GET", "Holdings").GetCustomAttribute<ZooidStreamAttribute>());
    }
}
