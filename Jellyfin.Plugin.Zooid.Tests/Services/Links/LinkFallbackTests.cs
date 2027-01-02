using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// Play-time fallback: a link streams from the server that won its file, and when that server is down,
/// full, or refuses, another server this one pulls from that maps the same folder stands in with the
/// same file.
/// </summary>
public class LinkFallbackTests
{
    private static readonly LinkEntry Link = new("/media/Movies/Film (2024)/Film (2024).strm", "/media/Movies/Film (2024)/Film (2024).mkv", "aaaa", "a", 1000);

    /// <summary>
    /// A play is reported to the server it streams from, except a holder, which has no users, so the link's own server hears of it.
    /// True: a play from a holder still shows on its source and counts as watched there.
    /// False: reports would go to a holder that cannot apply them, and the source would never see the play.
    /// </summary>
    [Fact]
    public void ReportedTo_HolderReportsToTheLinksOwnServer()
    {
        var other = new LinkRoute("b", "bbbb");

        Assert.Equal(new LinkRoute("a", "aaaa"), LinkFallback.ReportedTo(Link, new HolderRoute("d", "aaaa", "1000-abc")));
        Assert.Equal(new LinkRoute("a", "aaaa"), LinkFallback.ReportedTo(Link, null));
        Assert.Same(other, LinkFallback.ReportedTo(Link, other));
    }

    /// <summary>
    /// A link on any path of a split mapping maps back to the same file on the other server.
    /// True: a film placed on the second disk of a split still falls back to another server.
    /// False: only links under the mapping's first path could stream from anywhere else.
    /// </summary>
    [Fact]
    public void Alternates_LinkOnASplitPath_MapsBack()
    {
        var split = Server("b", "/src/b", localRoot: "/disk1/Movies");
        split.LibraryMappings[0].SplitRootPaths = new List<string> { "/media/Movies" };

        var alternate = Assert.Single(LinkFallback.Alternates(Config(Server("a", "/src/a"), split), Link));

        Assert.Equal("b", alternate.Server.Key);
        Assert.Equal("/src/b/Film (2024)/Film (2024).mkv", alternate.SourcePath);
    }

    /// <summary>
    /// A server whose mapping takes two folders there gives the path under each, the first folder first.
    /// True: a film in either folder on that server can stand in for the link.
    /// False: a film in the second folder could never stand in, since only the first folder was asked.
    /// </summary>
    [Fact]
    public void Alternates_TwoSourceFolders_GiveAPathUnderEach()
    {
        var two = Server("b", "/src/b1");
        two.LibraryMappings[0].SourceFolders = new List<string> { "/src/b1", "/src/b2" };

        var alternates = LinkFallback.Alternates(Config(Server("a", "/src/a"), two), Link).ToList();

        Assert.Equal(new[] { "/src/b1/Film (2024)/Film (2024).mkv", "/src/b2/Film (2024)/Film (2024).mkv" }, alternates.Select(a => a.SourcePath));
        Assert.All(alternates, a => Assert.Equal("b", a.Server.Key));
    }

    /// <summary>
    /// A link outside every path of a mapping has no alternate on that server.
    /// True: fallback asks only servers that sync the link's folder here.
    /// False: a server would be asked for a path made from a folder it does not map.
    /// </summary>
    [Fact]
    public void Alternates_LinkOutsideTheMapping_HasNone()
    {
        var other = Server("b", "/src/b", localRoot: "/disk1/Movies");
        other.LibraryMappings[0].SplitRootPaths = new List<string> { "/disk2/Movies" };

        Assert.Empty(LinkFallback.Alternates(Config(Server("a", "/src/a"), other), Link));
    }

    /// <summary>
    /// The alternates are the other pulled servers that map the link's folder, in priority order.
    /// True: fallback only tries servers that sync this folder here, highest priority first.
    /// False: fallback could ask the link's own server again, a server that is off, only receives, gives no Content, or maps another folder.
    /// </summary>
    [Fact]
    public void Alternates_AreOtherPulledServersThatMapTheFolder_InOrder()
    {
        var config = Config(
            Server("a", "/src/a"),
            Server("off", "/src/off", enabled: false),
            Server("push", "/src/push", mode: ServerMode.Push),
            Server("elsewhere", "/src/x", localRoot: "/media/Shows"),
            Server("unmapped", "/src/u", mappingOn: false),
            Server("contentOff", "/src/n"),
            Server("c", @"C:\films"),
            Server("b", "/src/b"));
        config.Servers.Single(s => s.Key == "contentOff").SyncContent = false;

        var alternates = LinkFallback.Alternates(config, Link).ToList();

        Assert.Equal(new[] { "c", "b" }, alternates.Select(a => a.Server.Key));
        Assert.Equal(@"C:\films\Film (2024)\Film (2024).mkv", alternates[0].SourcePath);
        Assert.Equal("/src/b/Film (2024)/Film (2024).mkv", alternates[1].SourcePath);
    }

    /// <summary>
    /// When the link's own server allows it, nothing else is asked.
    /// True: a healthy link costs one check, as before fallback existed.
    /// False: every press of play would query every other server.
    /// </summary>
    [Fact]
    public async Task Choose_PrimaryAllows_UsesItAlone()
    {
        var peers = new Peers { ["a"] = _ => Allowed("aaaa"), ["b"] = _ => Allowed("bbbb") };
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("a", "aaaa"), choice.Route);
        Assert.Equal(new[] { "a" }, peers.Asked.Select(r => r.Server));
    }

    /// <summary>
    /// When the link's own server refuses, the next server is asked by path and its id is used.
    /// True: a full or refusing source hands playback to another server that holds the same file.
    /// False: the user would be refused although another server could play it.
    /// </summary>
    [Fact]
    public async Task Choose_PrimaryRefuses_FallsBackByPath()
    {
        var peers = new Peers { ["a"] = _ => Refused("all link streams are in use"), ["b"] = _ => Allowed("bbbb") };
        var user = Guid.NewGuid();
        var b = Server("b", "/src/b");
        var choice = await Access(peers, Server("a", "/src/a"), b).ChooseAsync(Link, user, null, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
        var asked = peers.Asked.Single(r => r.Server == "b").Request;
        Assert.Equal(string.Empty, asked.ItemId);
        Assert.Equal("/src/b/Film (2024)/Film (2024).mkv", asked.Path);
        Assert.Equal(LinkViewer.IdFor(b, user), asked.ViewerId);
        Assert.False(asked.Probe);
    }

    /// <summary>
    /// A link's own server that cannot be reached is passed over.
    /// True: a source that is down does not stop playback when another holds the file.
    /// False: a dead source would block every link to it.
    /// </summary>
    [Fact]
    public async Task Choose_PrimaryDown_FallsBack()
    {
        var peers = new Peers { ["a"] = _ => throw new HttpRequestException("connection refused"), ["b"] = _ => Allowed("bbbb") };
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
    }

    /// <summary>
    /// A server whose file at that path differs in size is not the same file, so it is not used.
    /// True: playback never switches to a different encode the link's media info does not describe.
    /// False: a file of another length or codec would play under the link's details.
    /// </summary>
    [Fact]
    public async Task Choose_DifferentSize_IsNotUsed()
    {
        var peers = new Peers { ["a"] = _ => Refused("the file is no longer on the source"), ["b"] = _ => Allowed("bbbb", size: 999), ["c"] = _ => Allowed("cccc", size: 1000) };
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b"), Server("c", "/src/c")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("c", "cccc"), choice.Route);
    }

    /// <summary>
    /// When nobody allows it, the refusal is the link's own server's reason, naming the others tried.
    /// True: the user sees why the source refused and that fallback was tried.
    /// False: the message would hide the real reason behind a fallback's.
    /// </summary>
    [Fact]
    public async Task Choose_AllRefuse_GivesPrimaryReasonAndOthersTried()
    {
        var peers = new Peers
        {
            ["a"] = _ => Refused("the source allows 2 link streams at once and all are in use"),
            ["b"] = _ => Refused("the file is not on this server"),
            ["c"] = _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("A request body with an ItemId is required") }
        };
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b", name: "Bee"), Server("c", "/src/c", name: "Old")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Null(choice.Route);
        Assert.Equal("the source allows 2 link streams at once and all are in use Also tried Bee, Old.", ReasonText.English(choice.Refusal));
    }

    /// <summary>
    /// A link whose own server is removed here still plays from another server that holds the file.
    /// True: removing a server does not strand its links while the next sync moves them.
    /// False: those links would fail until the next sync.
    /// </summary>
    [Fact]
    public async Task Choose_PrimaryRemoved_FallsBack()
    {
        var peers = new Peers { ["b"] = _ => Allowed("bbbb") };
        var choice = await Access(peers, Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
    }

    /// <summary>
    /// The probe asks with no user and says it is the probe, and a skipped server is not asked.
    /// True: a link whose source is down still gets its media info from a server that holds the file.
    /// False: the probe would be refused for want of a user, or ask the server that just failed.
    /// </summary>
    [Fact]
    public async Task Choose_Probe_SkipsFailedServer_AndAsksAsProbe()
    {
        var peers = new Peers { ["a"] = _ => Allowed("aaaa"), ["b"] = _ => Allowed("bbbb") };
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, null, new[] { "A" }, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
        var asked = Assert.Single(peers.Asked);
        Assert.True(asked.Request.Probe);
        Assert.Null(asked.Request.ViewerId);
    }

    /// <summary>
    /// An allowed answer from a fallback that names no item cannot be streamed, so it is passed over.
    /// True: a malformed answer never routes playback to an empty item id.
    /// False: the stream would ask the server for no item.
    /// </summary>
    [Fact]
    public async Task Choose_AllowedWithoutItem_IsPassedOver()
    {
        var peers = new Peers { ["a"] = _ => Refused("no"), ["b"] = _ => Allowed(null) };
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Null(choice.Route);
    }

    /// <summary>
    /// A server that did not answer is not asked again for a minute while another can play the file.
    /// True: only the first play after a server goes down waits on it.
    /// False: every play would wait out the dead server's timeout before falling back.
    /// </summary>
    [Fact]
    public async Task Choose_ServerThatJustFailed_IsPassedOver()
    {
        var now = DateTime.UtcNow;
        var health = new LinkHealth(() => now);
        var peers = new Peers { ["a"] = _ => throw new HttpRequestException("connection refused"), ["b"] = _ => Allowed("bbbb") };
        var access = Access(peers, health, LinkAccess.Hedge, Server("a", "/src/a"), Server("b", "/src/b"));

        await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        peers.Asked.Clear();
        var choice = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
        Assert.Equal(new[] { "b" }, peers.Asked.Select(r => r.Server));

        now += LinkHealth.Remembered + TimeSpan.FromSeconds(1);
        peers["a"] = _ => Allowed("aaaa");
        Assert.Equal(new LinkRoute("a", "aaaa"), (await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route);
    }

    /// <summary>
    /// A server passed over for not answering is still asked when nobody else can play the file.
    /// True: a link with one source plays again the moment that source is back.
    /// False: a source that came back would stay refused for a minute.
    /// </summary>
    [Fact]
    public async Task Choose_PassedOverServer_IsAskedWhenNobodyElseCan()
    {
        var health = new LinkHealth();
        health.Failed("a");
        var peers = new Peers { ["a"] = _ => Allowed("aaaa"), ["b"] = _ => Refused("the file is not on this server") };
        var choice = await Access(peers, health, LinkAccess.Hedge, Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("a", "aaaa"), choice.Route);
        Assert.Equal(new[] { "b", "a" }, peers.Asked.Select(r => r.Server));
        Assert.False(health.IsDown("a"));
    }

    /// <summary>
    /// When the link's own server is slow to answer, the others are asked alongside it, and the first
    /// that allows the play is used.
    /// True: a server that hangs costs a short wait, not its whole timeout.
    /// False: play would wait the full timeout on a hung server before trying another.
    /// </summary>
    [Fact]
    public async Task Choose_SlowPrimary_UsesAnotherMeanwhile()
    {
        var peers = new Peers { ["a"] = _ => Allowed("aaaa"), ["b"] = _ => Allowed("bbbb") };
        peers.Delays["a"] = TimeSpan.FromSeconds(30);
        var started = DateTime.UtcNow;
        var choice = await Access(peers, new LinkHealth(), TimeSpan.FromMilliseconds(50), Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// The others are asked together, and the highest in priority that allows the play wins, however
    /// quickly a lower one answers.
    /// True: fallback keeps the Servers page's order.
    /// False: whichever server answered first would be used.
    /// </summary>
    [Fact]
    public async Task Choose_Alternates_AskedTogether_PriorityWins()
    {
        var peers = new Peers { ["a"] = _ => Refused("no"), ["b"] = _ => Allowed("bbbb"), ["c"] = _ => Allowed("cccc") };
        peers.Delays["b"] = TimeSpan.FromMilliseconds(300);
        var choice = await Access(peers, Server("a", "/src/a"), Server("b", "/src/b"), Server("c", "/src/c")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("b", "bbbb"), choice.Route);
        Assert.Contains("c", peers.Asked.Select(r => r.Server));
    }

    /// <summary>
    /// A grant keeps the server it was routed to, and can be moved to another while live, never revived.
    /// True: the stream, its reports, and remote control all follow the server actually streaming.
    /// False: reads would go back to the failed server, or a lapsed grant would reopen the link.
    /// </summary>
    [Fact]
    public void Grants_KeepAndMoveTheRoute()
    {
        var now = DateTime.UtcNow;
        var grants = new LinkGrants(() => now);
        var user = Guid.NewGuid();
        var b = new LinkRoute("b", "bbbb");

        grants.Grant("link", user, b);
        Assert.Equal(b, grants.RouteFor("link", user));
        Assert.Equal(b, grants.Use("link")!.Route);

        var c = new LinkRoute("c", "cccc");
        grants.Reroute("link", user, c);
        Assert.Equal(c, grants.RouteFor("link", user));

        now += LinkGrants.InUse + TimeSpan.FromSeconds(1);
        grants.Reroute("link", user, b);
        Assert.Null(grants.RouteFor("link", user));
        Assert.Null(grants.Use("link"));
    }

    /// <summary>
    /// The probe's grant can be moved too, under the empty id.
    /// True: a probe that fell back keeps reading from the server that stood in.
    /// False: each of the probe's reads would retry the failed server first.
    /// </summary>
    [Fact]
    public void Grants_ProbeRoute_CanMove()
    {
        var grants = new LinkGrants();
        grants.GrantProbe("link");
        Assert.Null(grants.Use("link")!.Route);

        grants.Reroute("link", Guid.Empty, new LinkRoute("b", "bbbb"));

        Assert.Equal(new LinkRoute("b", "bbbb"), grants.Use("link")!.Route);
    }

    /// <summary>
    /// While every server rates this one Medium the link's own server is asked alone, and once one rates it otherwise every server is asked and the best rated wins.
    /// True: a server that would rather not serve this one hands plays to one that wants them.
    /// False: ratings would be ignored, or a healthy link would query every server on every play.
    /// </summary>
    [Fact]
    public async Task Choose_ARatingOtherThanMedium_PicksTheBestRated()
    {
        var peers = new Peers { ["a"] = _ => Rated("aaaa", ReaderRating.Low), ["b"] = _ => Rated("bbbb", ReaderRating.High) };
        var access = Access(peers, Server("a", "/src/a"), Server("b", "/src/b"));

        var first = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        var askedFirst = peers.Asked.Select(r => r.Server).ToList();
        peers.Asked.Clear();
        var second = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(new LinkRoute("a", "aaaa"), first.Route);
        Assert.Equal(new[] { "a" }, askedFirst);
        Assert.Equal(new LinkRoute("b", "bbbb"), second.Route);
        Assert.Equal(new[] { "a", "b" }, peers.Asked.Select(r => r.Server).OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>
    /// With ratings in play, rank and room decide between servers that rate this one the same.
    /// True: the higher ranked server takes the play, and one with no room yields to the next.
    /// False: ratings would override this server's own order even when they agree.
    /// </summary>
    [Fact]
    public async Task Choose_SameRating_RankAndRoomDecide()
    {
        var peers = new Peers { ["a"] = _ => Rated("aaaa", ReaderRating.High), ["b"] = _ => Rated("bbbb", ReaderRating.High), ["c"] = _ => Rated("cccc", ReaderRating.High) };
        var access = Access(peers, Server("a", "/src/a"), Server("b", "/src/b"), Server("c", "/src/c"));
        await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        var ranked = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        peers["a"] = _ => Rated("aaaa", ReaderRating.High, inUse: 3, limit: 3);
        var full = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal("a", ranked.Route!.ServerKey);
        Assert.Equal("b", full.Route!.ServerKey);
    }

    /// <summary>
    /// A server that rates this one None plays a link only when no other server allows it.
    /// True: such a server is a last resort, and still saves the play when it is the only one.
    /// False: it would be picked first, or never at all.
    /// </summary>
    [Fact]
    public async Task Choose_RatedNone_IsTheLastResort()
    {
        var peers = new Peers { ["a"] = _ => Rated("aaaa", ReaderRating.None), ["b"] = _ => Rated("bbbb", ReaderRating.Low) };
        var access = Access(peers, Server("a", "/src/a"), Server("b", "/src/b"));
        await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        var withOther = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        peers["b"] = _ => Refused("the file is not on this server");
        var alone = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        peers["a"] = _ => Json(new LinkStreamCheckResponse { Allowed = false, Reason = "all link streams are in use", ReaderRating = ReaderRating.None });
        var nobody = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal("b", withOther.Route!.ServerKey);
        Assert.Equal("a", alone.Route!.ServerKey);
        Assert.Null(nobody.Route);
        Assert.Equal("all link streams are in use Also tried b.", ReasonText.English(nobody.Refusal));
    }

    private static HttpResponseMessage Rated(string itemId, ReaderRating rating, int inUse = 0, int limit = 0)
        => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = itemId, Size = 1000, StreamsInUse = inUse, StreamLimit = limit, ReaderRating = rating });

    private static HttpResponseMessage Allowed(string? itemId, long size = 1000)
        => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = itemId, Size = size });

    private static HttpResponseMessage Busy(string? itemId, int inUse, int limit)
        => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = itemId, Size = 1000, StreamsInUse = inUse, StreamLimit = limit });

    // A play already going: allowed, then used, so it counts as streaming from its server.
    private static void Play(LinkGrants grants, string linkId, string serverKey)
    {
        var user = Guid.NewGuid();
        grants.Grant(linkId, user, new LinkRoute(serverKey, serverKey));
        grants.Refresh(linkId, user);
    }

    /// <summary>
    /// The link's own server keeps a play while it is doing nothing for this server. Once it is
    /// streaming, the first server down the list that is idle takes the next play, and with none idle
    /// the best of rank and work does.
    /// True: plays spread over the servers that hold a film, highest in the list first.
    /// False: every play lands on one server until it refuses, while another sits idle.
    /// </summary>
    [Fact]
    public async Task Choose_SpreadsPlays_IdleFirstThenBestOfRankAndWork()
    {
        var a = Server("a", "/src/a");
        var b = Server("b", "/src/b");
        var c = Server("c", "/src/c");

        var idle = new Peers { ["a"] = _ => Busy("aaaa", 0, 3), ["b"] = _ => Busy("bbbb", 0, 2), ["c"] = _ => Busy("cccc", 0, 2) };
        Assert.Equal("a", (await Access(idle, a, b, c).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route!.ServerKey);

        var firstBusy = new Peers { ["a"] = _ => Busy("aaaa", 1, 3), ["b"] = _ => Busy("bbbb", 0, 2), ["c"] = _ => Busy("cccc", 0, 2) };
        Assert.Equal("b", (await Access(firstBusy, a, b, c).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route!.ServerKey);

        var allBusy = new Peers { ["a"] = _ => Busy("aaaa", 2, 3), ["b"] = _ => Busy("bbbb", 1, 2), ["c"] = _ => Busy("cccc", 1, 4) };
        Assert.Equal("b", (await Access(allBusy, a, b, c).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route!.ServerKey);

        var tied = new Peers { ["a"] = _ => Busy("aaaa", 1, 3), ["b"] = _ => Busy("bbbb", 1, 3), ["c"] = _ => Busy("cccc", 2, 4) };
        Assert.Equal("a", (await Access(tied, a, b, c).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route!.ServerKey);
    }

    /// <summary>
    /// This server's own limits: how many links it takes from one server at once, and how many it
    /// streams in all. A server at its limit here is not asked and the next is used. At the limit in
    /// all, the play is refused. A play already going is not counted against itself.
    /// True: the limits set here hold, whatever each source would allow.
    /// False: one server could be handed every stream, or the total could run past what was set.
    /// </summary>
    [Fact]
    public async Task Choose_HoldsThisServersOwnLimits()
    {
        var a = Server("a", "/src/a");
        a.LinkTakeMaxStreams = 1;
        var b = Server("b", "/src/b");
        var peers = new Peers { ["a"] = _ => Allowed("aaaa"), ["b"] = _ => Allowed("bbbb") };
        var grants = new LinkGrants();
        var access = Access(peers, a, b);
        access.Grants = grants;

        Play(grants, "other-film", "a");
        var choice = await access.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        Assert.Equal("b", choice.Route!.ServerKey);
        Assert.DoesNotContain(peers.Asked, asked => asked.Server == "a");

        // The play already going on a is chosen for again, and is still a's.
        var watching = Guid.NewGuid();
        grants.Grant(Link.LinkId, watching, new LinkRoute("a", "aaaa"));
        grants.Refresh(Link.LinkId, watching);
        var limited = Access(peers, Server("a", "/src/a"), b);
        limited.Grants = new LinkGrants();
        limited.Grants.Grant(Link.LinkId, watching, new LinkRoute("a", "aaaa"));
        limited.Grants.Refresh(Link.LinkId, watching);
        Assert.Equal("a", (await limited.ChooseAsync(Link, watching, null, CancellationToken.None)).Route!.ServerKey);

        // Two in all, and two are streaming.
        var capped = new LinkAccess(new FakeConfig(new PluginConfiguration { Servers = new List<SourceServer> { Server("a", "/src/a"), b }, LinkMaxStreamsTotal = 2 }), new Factory(peers), NullLogger<LinkAccess>.Instance, new LinkHealth(), LinkAccess.Hedge)
        {
            Grants = grants
        };
        Play(grants, "third-film", "b");
        var refused = await capped.ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None);
        Assert.Null(refused.Route);
        Assert.Contains("the most it streams at once", ReasonText.English(refused.Refusal), StringComparison.Ordinal);
    }

    private static readonly ConversionWish Hevc = new() { VideoCodecs = [ConversionVideoCodec.Hevc], VideoCodec = ConversionVideoCodec.Hevc };
    private static readonly string HevcText = ConversionProfiles.FormatText(Hevc, false)!;

    private static HttpResponseMessage Holds(string format, long madeFrom = 1000, int load = 0, long size = 300) => Json(new LinkStreamCheckResponse
    {
        Allowed = false,
        Load = new PeerLoad { Streams = load },
        Copy = new LinkCopyOffer
        {
            ItemId = new string('c', 32),
            Size = size,
            Extension = ".mp4",
            RunTimeTicks = 9,
            Conversion = new ConversionRecord(madeFrom, format),
            Streams = [new() { Type = MediaStreamType.Video }, new() { Type = MediaStreamType.Audio, Index = 1 }]
        }
    });

    private static HttpResponseMessage Converts(string itemId, int load = 0)
        => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = itemId, Size = 1000, ConvertsStreams = true, Load = new PeerLoad { Conversions = load } });

    private static async Task<string> Compare(Peers peers)
    {
        var access = Access(peers, peers.Keys.Select(k => Server(k, "/src/" + k)).ToArray());
        return string.Join(' ', (await access.CompareAsync(Link, Guid.NewGuid(), Hevc, null, CancellationToken.None)).Select(o => o.Route.ServerKey + (o.Copy is null ? string.Empty : "*")));
    }

    /// <summary>
    /// A has the original and converts, C holds it as HEVC, which is wanted, and D as AV1.
    /// True: C's copy comes first, then the server that converts, then the rest, and the busier of two converting servers comes last.
    /// False: a film would be converted again though the pool has it, or on the busiest server.
    /// </summary>
    [Fact]
    public async Task Compare_WantedCopyThenConvertingThenRest()
    {
        Assert.Equal("c* a d*", await Compare(new Peers { ["a"] = _ => Converts("aaaa"), ["d"] = _ => Holds("AV1"), ["c"] = _ => Holds(HevcText) }));
        Assert.Equal("b a d*", await Compare(new Peers { ["a"] = _ => Converts("aaaa", 3), ["b"] = _ => Converts("bbbb"), ["d"] = _ => Holds("AV1") }));
    }

    /// <summary>
    /// A has the original and does not convert, and C and D hold copies in other formats. HEVC is wanted, and the original is in HEVC, in AVC, or unknown.
    /// True: the file with the fewest parts outside the format comes first, and an unknown original last.
    /// False: a viewer would get a stream the player has to convert while a fitting one is there.
    /// </summary>
    [Theory]
    [InlineData("hevc", "a d* c*")]
    [InlineData("h264", "d* a c*")]
    [InlineData(null, "d* c* a")]
    public async Task Compare_NoWantedFormat_ClosestFirst(string? codec, string order)
    {
        static HttpResponseMessage Copy(string video, string extension) => Json(new LinkStreamCheckResponse
        {
            Allowed = false,
            Copy = new LinkCopyOffer
            {
                ItemId = new string('c', 32), Size = 300, Extension = extension, RunTimeTicks = TimeSpan.TicksPerHour, Conversion = new ConversionRecord(1000, "other"),
                Streams = [new() { Type = MediaStreamType.Video, Codec = video }, new() { Type = MediaStreamType.Audio, Index = 1, Codec = "aac" }]
            }
        });
        var peers = new Peers { ["a"] = _ => Allowed("aaaa", 1000), ["c"] = _ => Copy("h264", ".mkv"), ["d"] = _ => Copy("hevc", ".mkv") };
        var wish = new ConversionWish { Containers = [ConversionContainer.Mkv], Container = ConversionContainer.Mkv, VideoCodecs = [ConversionVideoCodec.Hevc], VideoCodec = ConversionVideoCodec.Hevc };
        var original = codec is null ? null : new ConversionSource(Guid.NewGuid(), "/src/a/Film.mkv", false, [new() { Type = MediaStreamType.Video, Codec = codec }], 1000, TimeSpan.Zero);

        var offers = await Access(peers, peers.Keys.Select(k => Server(k, "/src/" + k)).ToArray()).CompareAsync(Link, Guid.NewGuid(), wish, original, CancellationToken.None);

        Assert.Equal(order, string.Join(' ', offers.Select(o => o.Route.ServerKey + (o.Copy is null ? string.Empty : "*"))));
    }

    /// <summary>
    /// C's copy was made from another original, or C offers a different file as the original, or C is down.
    /// True: only A is left.
    /// False: a viewer would see an older cut, or another film.
    /// </summary>
    [Fact]
    public async Task Compare_OnlyTheVeryOriginalCounts()
    {
        Assert.Equal("a", await Compare(new Peers { ["a"] = _ => Converts("aaaa"), ["c"] = _ => Holds(HevcText, madeFrom: 999) }));
        Assert.Equal("a", await Compare(new Peers { ["a"] = _ => Converts("aaaa"), ["c"] = _ => Allowed("cccc", 999) }));
        Assert.Equal("a", await Compare(new Peers { ["a"] = _ => Converts("aaaa"), ["c"] = _ => throw new HttpRequestException("down") }));
    }

    /// <summary>
    /// A link plays without conversion, and a server answers with a converted copy.
    /// True: it is refused, so the original streams from A however busy A is.
    /// False: a converted copy would pass for the original in every normal play.
    /// </summary>
    [Fact]
    public async Task Choose_NeverTakesAConvertedCopy()
    {
        var peers = new Peers { ["a"] = _ => Busy("aaaa", 2, 3), ["c"] = _ => Holds(HevcText) };

        Assert.Equal("a", (await Access(peers, Server("a", "/src/a"), Server("c", "/src/c")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route!.ServerKey);
    }

    /// <summary>
    /// A is idle for this server but works for others, or sends less than the film needs. B is idle and fast.
    /// True: the play goes to B.
    /// False: a film would stutter from a loaded server while a free one stands by.
    /// </summary>
    [Theory]
    [InlineData(2, 0, 0)]
    [InlineData(0, 5, 20)]
    public async Task Choose_PassesOverABusyOrSlowServer(int work, int allowedMbps, int neededMbps)
    {
        var peers = new Peers
        {
            ["a"] = _ => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = "aaaa", Size = 1000, FileMbps = neededMbps, Load = new PeerLoad { Conversions = work, StreamMbps = allowedMbps } }),
            ["b"] = _ => Allowed("bbbb")
        };

        Assert.Equal("b", (await Access(peers, Server("a", "/src/a"), Server("b", "/src/b")).ChooseAsync(Link, Guid.NewGuid(), null, CancellationToken.None)).Route!.ServerKey);
    }

    private static HttpResponseMessage Refused(string reason)
        => Json(new LinkStreamCheckResponse { Allowed = false, Reason = reason });

    private static HttpResponseMessage Json(object body)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static PluginConfiguration Config(params SourceServer[] servers) => new() { Servers = servers.ToList() };

    private static SourceServer Server(string key, string sourceRoot, bool enabled = true, ServerMode mode = ServerMode.Pull, string localRoot = "/media/Movies", bool mappingOn = true, string? name = null)
        => new()
        {
            Key = key,
            Name = name ?? key,
            Url = $"http://{key}",
            Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = true },
            IsEnabled = enabled,
            Mode = mode,
            LibraryMappings = new List<LibraryMapping> { new() { SourceRootPath = sourceRoot, LocalRootPath = localRoot, IsEnabled = mappingOn } }
        };

    private static LinkAccess Access(Peers peers, params SourceServer[] servers)
        => Access(peers, new LinkHealth(), LinkAccess.Hedge, servers);

    private static LinkAccess Access(Peers peers, LinkHealth health, TimeSpan hedge, params SourceServer[] servers)
    {
        return new LinkAccess(new FakeConfig(Config(servers)), new Factory(peers), NullLogger<LinkAccess>.Instance, health, hedge);
    }

    private sealed class Peers : Dictionary<string, Func<LinkStreamCheckRequest, HttpResponseMessage>>
    {
        public Peers()
            : base(StringComparer.OrdinalIgnoreCase)
        {
        }

        public List<(string Server, LinkStreamCheckRequest Request)> Asked { get; } = new();

        public Dictionary<string, TimeSpan> Delays { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Factory : ISourceServerClientFactory
    {
        private readonly Peers _peers;

        public Factory(Peers peers) => _peers = peers;

        public SourceServerClient Create(SourceServer server)
            => new(NullLogger<SourceServerClient>.Instance, new HttpClient(new Handler(_peers, server.Key)), server.Url, "0");
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Peers _peers;
        private readonly string _key;

        public Handler(Peers peers, string key)
        {
            _peers = peers;
            _key = key;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonSerializer.Deserialize<LinkStreamCheckRequest>(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            lock (_peers.Asked)
            {
                _peers.Asked.Add((_key, body));
            }

            if (_peers.Delays.TryGetValue(_key, out var delay))
            {
                await Task.Delay(delay, cancellationToken);
            }

            return _peers[_key](body);
        }
    }

    private sealed class FakeConfig : IPluginConfigurationManager
    {
        public FakeConfig(PluginConfiguration configuration) => Configuration = configuration;

        public PluginConfiguration Configuration { get; }

        public string LocalServerName => string.Empty;

        public string PluginVersion => "0.0.0-test";

        public void ReplaceConfiguration(PluginConfiguration configuration)
        {
        }

        public void SaveConfiguration()
        {
        }

        public string GetTempDownloadPath() => string.Empty;
    }
}
