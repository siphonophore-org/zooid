using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Peer;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The peer routes answer a server only as this server lists it, take nothing from a request no connection signed, and hold a connection to its Plays as user.
/// </summary>
public sealed class PeerControllerTests : IDisposable
{
    private const string PeerId = ControllerTestHarness.PeerId;
    private static readonly Guid Own = Guid.Parse("22222222222222222222222222222222");
    private static readonly Guid ItemId = Guid.Parse("11111111111111111111111111111111");

    private readonly ControllerTestHarness _harness = new();

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// Capabilities name this server, its plugin and protocol versions, and the kinds whose sync type is on.
    /// True: a caller learns what this server speaks and applies before it queues work.
    /// False: a caller would send hints this server drops, or could not tell its protocol.
    /// </summary>
    [Fact]
    public void GetCapabilities_ModulesOn_NamesThisServerAndWhatItApplies()
    {
        var config = _harness.Config.Configuration;
        (config.EnableMetadataSync, config.EnablePeopleSync, config.EnableContentSync) = (false, true, true);

        var result = _harness.PeerRoutes().GetCapabilities();

        var body = Assert.IsType<PeerCapabilities>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((_harness.Identity.ServerId(), "0.0.0-test"), (body.ServerId, body.PluginVersion));
        Assert.Equal((HintProtocol.ProtocolVersion, HintProtocol.MinProtocolVersion), (body.ProtocolVersion, body.MinProtocolVersion));
        Assert.Equal(new[] { "People", "Content" }, body.Accepts);
        Assert.Empty(body.Features);
    }

    /// <summary>
    /// The link feature is offered only while some Push or Sync entry allows linking.
    /// True: a peer learns it may link here only when an entry lets it.
    /// False: every peer would try to link to a server that refuses them all.
    /// </summary>
    [Theory]
    [InlineData(ServerMode.Sync, true, true)]
    [InlineData(ServerMode.Push, true, true)]
    [InlineData(ServerMode.Pull, true, false)]
    [InlineData(ServerMode.Sync, false, false)]
    public void GetCapabilities_Linking_IsOfferedOnlyWhenAnEntryAllowsIt(ServerMode mode, bool allowLinking, bool offered)
    {
        _harness.AddPeer(mode).AllowLinking = allowLinking;

        var result = _harness.PeerRoutes().GetCapabilities();

        var body = Assert.IsType<PeerCapabilities>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(offered ? 1 : 0, body.Features.Count);
    }

    /// <summary>
    /// A sender is taken only when its request was signed by an accepted connection.
    /// True: the route answers only the connection that signed.
    /// False: a caller could read another server's hints.
    /// </summary>
    [Theory]
    [InlineData(PeerId, StatusCodes.Status200OK)]
    [InlineData("ffffffffffffffffffffffffffffffff", StatusCodes.Status403Forbidden)]
    [InlineData(null, StatusCodes.Status403Forbidden)]
    public void Status_Sender_IsTakenOnlyWhenSigned(string? signedBy, int status)
    {
        _harness.AddPeer();

        var result = _harness.PeerRoutes(signedBy).Status();

        Assert.Equal(status, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(result.Result).StatusCode);
    }

    /// <summary>
    /// Status answers with the hints this server still holds from the signing connection and those of its it finished, and no other server's.
    /// True: a sender can settle its own rows against what the receiver holds.
    /// False: a sender would read, and settle against, another server's hints.
    /// </summary>
    [Fact]
    public void Status_SignedSender_ReadsOnlyItsOwnHints()
    {
        var controller = ConnectedRoutes();
        Receive(PeerId, "1");
        Receive(PeerId, "2");
        Receive("ffffffffffffffffffffffffffffffff", "3");
        _harness.InboundWorker.Dismiss(_harness.Inbound.GetAll().Single(r => r.HintId == PeerId + ":2").Id);
        _harness.InboundWorker.Dismiss(_harness.Inbound.GetAll().Single(r => r.OriginServerId != PeerId).Id);

        var result = controller.Status();

        var body = Assert.IsType<QueueStatusResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(_harness.Identity.ServerId(), body.ServerId);
        Assert.Equal(PeerId + ":1", Assert.Single(body.Inbound).HintId);
        Assert.Equal(PeerId + ":2", Assert.Single(body.CompletedHints).HintId);
    }

    /// <summary>
    /// A hint batch without a body or a list, or with too many hints, is refused with 400 before the sender is checked.
    /// True: a malformed batch stores nothing.
    /// False: a malformed batch would reach triage, or a huge one would be read in full.
    /// </summary>
    [Theory]
    [InlineData("no-body")]
    [InlineData("no-items")]
    [InlineData("too-many")]
    public void Queue_MalformedBatch_Answers400(string scenario)
    {
        var controller = ConnectedRoutes();
        var request = scenario switch
        {
            "no-body" => null,
            "no-items" => new QueueRequest { Items = null! },
            _ => new QueueRequest { Items = Enumerable.Range(0, HintProtocol.MaxHintsPerRequest + 1).Select(i => Hint(i.ToString())).ToList() }
        };

        var result = controller.Queue(request!);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal(0, _harness.Inbound.Count());
    }

    /// <summary>
    /// A batch with a hint that has no ID, an ID that is too long, or a null entry is refused whole.
    /// True: nothing of the batch is stored, since the sender matches answers by ID.
    /// False: part of a batch would be stored with answers the sender cannot match.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("too-long")]
    [InlineData("null-entry")]
    public void Queue_HintWithoutAUsableId_RefusesTheWholeBatch(string scenario)
    {
        var controller = ConnectedRoutes();
        var bad = scenario == "null-entry" ? null : Hint("x");
        if (bad is not null)
        {
            bad.HintId = scenario == "too-long" ? new string('a', HintTriage.MaxIdLength + 1) : scenario;
        }

        var result = controller.Queue(new QueueRequest { Items = { Hint("1"), bad! } });

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal(0, _harness.Inbound.Count());
    }


    /// <summary>
    /// A full batch of the largest size, and an empty one, are both answered 200 with one result per hint.
    /// True: the size limit holds at its edge, and an empty batch is harmless.
    /// False: the largest allowed batch would be refused, or an empty one would fail.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(HintProtocol.MaxHintsPerRequest)]
    public void Queue_BatchWithinTheLimit_AnswersOneResultPerHint(int count)
    {
        var controller = ConnectedRoutes();
        var request = new QueueRequest { Items = Enumerable.Range(0, count).Select(i => Hint(i.ToString())).ToList() };

        var result = controller.Queue(request);

        var body = Assert.IsType<QueueResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(request.Items.Select(h => h.HintId), body.Items.Select(r => r.HintId));
    }

    /// <summary>
    /// A completion batch is refused with 400 when it has no body or list, holds a null, or is too large, and by the sender check when the sender is unknown.
    /// True: only a proven sender's well formed completions settle rows.
    /// False: any caller could mark another server's hints as finished.
    /// </summary>
    [Theory]
    [InlineData("no-body", StatusCodes.Status400BadRequest)]
    [InlineData("no-items", StatusCodes.Status400BadRequest)]
    [InlineData("null-entry", StatusCodes.Status400BadRequest)]
    [InlineData("too-many", StatusCodes.Status400BadRequest)]
    [InlineData("unknown-sender", StatusCodes.Status403Forbidden)]
    [InlineData("valid", StatusCodes.Status200OK)]
    public void Complete_Batch_IsTakenOnlyWhenWellFormedAndProven(string scenario, int status)
    {
        _harness.AddPeer(ServerMode.Sync);
        var controller = _harness.PeerRoutes(scenario == "unknown-sender" ? "ffffffffffffffffffffffffffffffff" : PeerId);
        var request = scenario switch
        {
            "no-body" => null,
            "no-items" => new CompleteRequest { Items = null! },
            "null-entry" => new CompleteRequest { Items = { null! } },
            "too-many" => new CompleteRequest { Items = Enumerable.Range(0, HintProtocol.MaxHintsPerRequest + 1).Select(i => new CompletedHint { HintId = i.ToString() }).ToList() },
            "unknown-sender" => new CompleteRequest(),
            _ => new CompleteRequest { Items = { new CompletedHint { HintId = "never-sent" } } }
        };

        var result = controller.Complete(request!);

        var answer = Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(result.Result);
        Assert.Equal(status, answer.StatusCode);
        if (answer is ObjectResult { Value: { } value } && scenario == "valid")
        {
            Assert.Equal(0, value.GetType().GetProperty("Removed")!.GetValue(value));
        }
    }

    /// <summary>
    /// Interest tells a server this one pulls from what to announce, and tells a Push only entry to announce nothing.
    /// True: a peer this server only sends to does not waste hints on it.
    /// False: every listed server would announce every change here, whichever way the entry points.
    /// </summary>
    [Theory]
    [InlineData(ServerMode.Sync, false)]
    [InlineData(ServerMode.Pull, false)]
    [InlineData(ServerMode.Push, true)]
    public void Interest_ByDirection_IsNoneForAnEntryThisServerDoesNotPull(ServerMode mode, bool none)
    {
        _harness.Config.Configuration.EnableMetadataSync = true;
        var controller = ConnectedRoutes(mode);

        var result = controller.Interest();

        var body = Assert.IsType<PeerInterest>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(none, body.Revision == "none");
        Assert.Equal(none, body.Kinds.Count == 0);
    }

    /// <summary>
    /// Interest is refused to a request no connection signed.
    /// True: only a connected server learns what this one wants announced.
    /// False: any caller could read which libraries and users this server syncs.
    /// </summary>
    [Fact]
    public void Interest_UnsignedSender_IsRefused()
    {
        _harness.AddPeer();

        var result = _harness.PeerRoutes(signedBy: null).Interest();

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(result.Result).StatusCode);
    }

    /// <summary>
    /// A vouch is about the connection that asked, signed with this server's key, and holds for its hour.
    /// True: a holder can check that the caller is this server's connection without asking this server.
    /// False: a vouch could be shown for another server, forged, or not checked at all.
    /// </summary>
    [Fact]
    public void Vouch_IsAboutTheCallerOnly()
    {
        _harness.AddPeer();
        var time = new ManualTimeProvider();
        var self = Jellyfin.Plugin.Zooid.Services.Connections.PublicIdentity.Of(_harness.Identity.Get());

        var vouch = Assert.IsType<PeerVouch>(Assert.IsType<OkObjectResult>(_harness.PeerRoutes().Vouch(time).Result).Value).Vouch;

        Assert.True(Jellyfin.Plugin.Zooid.Services.Connections.ConnectionVouch.Check(vouch, self.ServerId, self.SigningPublicKey, PeerId, time.GetUtcNow()));
        Assert.False(Jellyfin.Plugin.Zooid.Services.Connections.ConnectionVouch.Check(vouch, self.ServerId, self.SigningPublicKey, "other-id", time.GetUtcNow()));
        Assert.Equal(time.GetUtcNow() + Jellyfin.Plugin.Zooid.Services.Connections.ConnectionVouch.Lifetime, Jellyfin.Plugin.Zooid.Services.Connections.ConnectionVouch.ExpiresOf(vouch));
    }

    /// <summary>
    /// A vouch is refused to a request no connection signed, and to a connection turned off here.
    /// True: only a connection that is on can show holders this server's word.
    /// False: anyone, or a connection this server cut off, could read what holders keep from this server.
    /// </summary>
    [Fact]
    public void Vouch_UnsignedOrOff_IsRefused()
    {
        var peer = _harness.AddPeer();
        var time = new ManualTimeProvider();

        var unsigned = _harness.PeerRoutes(signedBy: null).Vouch(time);
        peer.IsEnabled = false;
        var off = _harness.PeerRoutes().Vouch(time);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(unsigned.Result).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(off.Result).StatusCode);
    }

    /// <summary>
    /// A lookup that names nothing, or whose fields are too long or too many, is refused with 400.
    /// True: a malformed lookup never reaches the library.
    /// False: an oversized lookup would run an unbounded query.
    /// </summary>
    [Theory]
    [InlineData("no-body")]
    [InlineData("empty")]
    [InlineData("blank-path")]
    [InlineData("path-too-long")]
    [InlineData("name-too-long")]
    [InlineData("type-too-long")]
    [InlineData("too-many-ids")]
    [InlineData("too-many-series-ids")]
    public void Lookup_MalformedRequest_Answers400(string scenario)
    {
        var ids = Enumerable.Range(0, PeerItemLookup.MaxProviderIds + 1).ToDictionary(i => "p" + i, i => "v");
        var request = scenario switch
        {
            "no-body" => null,
            "empty" => new PeerLookupRequest { ProviderIds = new(), SeriesProviderIds = new() },
            "blank-path" => new PeerLookupRequest { Path = " ", Name = " " },
            "path-too-long" => new PeerLookupRequest { Path = new string('a', 4097) },
            "name-too-long" => new PeerLookupRequest { Name = new string('a', 513) },
            "type-too-long" => new PeerLookupRequest { Name = "x", ItemType = new string('a', 129) },
            "too-many-ids" => new PeerLookupRequest { Name = "x", ProviderIds = ids },
            _ => new PeerLookupRequest { Name = "x", SeriesProviderIds = ids }
        };

        var result = _harness.PeerRoutes().Lookup(request!, _harness.UserManager, _harness.Library);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Empty(_harness.LocalItemsStub.Calls);
    }

    /// <summary>
    /// A media segment read with no body, no ids, too many ids, or an id too long to be one is refused with 400.
    /// True: a malformed request reads nothing.
    /// False: a huge batch would read every file's segments in one request.
    /// </summary>
    [Theory]
    [InlineData("no-body")]
    [InlineData("empty")]
    [InlineData("too-many")]
    [InlineData("too-long")]
    public async Task Segments_MalformedRequest_Answers400(string scenario)
    {
        var request = scenario switch
        {
            "no-body" => null,
            "empty" => new PeerSegmentsRequest(),
            "too-many" => new PeerSegmentsRequest { ItemIds = Enumerable.Range(0, PeerSegmentsRequest.MaxItems + 1).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList() },
            _ => new PeerSegmentsRequest { ItemIds = { new string('a', 65) } }
        };
        var (segments, segmentsStub) = InterfaceStub.Create<MediaBrowser.Controller.MediaSegments.IMediaSegmentManager>();

        var result = await _harness.PeerRoutes().Segments(request!, new Jellyfin.Plugin.Zooid.Services.Peer.PeerSegmentReader(_harness.Library, segments, new Jellyfin.Plugin.Zooid.Services.MetadataSync.MediaSegmentStore(_harness.Provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<Jellyfin.Plugin.Zooid.Services.MetadataSync.MediaSegmentStore>.Instance)));

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Empty(segmentsStub.Calls);
    }

    /// <summary>
    /// A media segment read of the most ids allowed is answered, one entry for each id.
    /// True: the limit holds at its edge, and an item this server lacks is a plain answer.
    /// False: a full batch would be refused, or a miss would fail the batch.
    /// </summary>
    [Fact]
    public async Task Segments_FullBatch_AnswersEachId()
    {
        var ids = Enumerable.Range(0, PeerSegmentsRequest.MaxItems).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        var segments = InterfaceStub.Create<MediaBrowser.Controller.MediaSegments.IMediaSegmentManager>().Proxy;

        var result = await _harness.PeerRoutes().Segments(new PeerSegmentsRequest { ItemIds = ids }, new Jellyfin.Plugin.Zooid.Services.Peer.PeerSegmentReader(_harness.Library, segments, new Jellyfin.Plugin.Zooid.Services.MetadataSync.MediaSegmentStore(_harness.Provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<Jellyfin.Plugin.Zooid.Services.MetadataSync.MediaSegmentStore>.Instance)));

        var body = Assert.IsType<PeerSegmentsResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(ids, body.Items.Select(i => i.ItemId));
        Assert.All(body.Items, i => Assert.False(i.Found));
    }

    /// <summary>
    /// A lookup at the longest allowed path is answered, and a path this server does not hold is not found.
    /// True: the length limit holds at its edge, and a miss is a plain answer.
    /// False: a long but valid path would be refused, or a miss would be an error.
    /// </summary>
    [Fact]
    public void Lookup_PathNotHere_AnswersNotFound()
    {
        var result = _harness.PeerRoutes().Lookup(new PeerLookupRequest { Path = new string('a', 4096) }, _harness.UserManager, _harness.Library);

        var body = Assert.IsType<PeerLookupResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((false, null), (body.Found, body.ItemId));
    }

    /// <summary>
    /// A connection with no Plays as user is told the item a path names, and one whose Plays as user is gone is told nothing.
    /// True: a connection cannot learn that an item exists unless the user it reads as can see it.
    /// False: a connection held to one user could probe the whole library by path.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Lookup_ItemFound_IsToldOnlyToACallerThatMaySeeIt(bool scoped, bool found)
    {
        _harness.LocalItemsStub.Answer(nameof(ILocalItems.FindByPath), _ => new Movie { Id = ItemId, Path = "/m/Film.mkv" });
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), args => args[0] is Guid id && id == ItemId ? new Movie { Id = ItemId, Path = "/m/Film.mkv" } : null);
        _harness.AddPeer().OfferedLibraryIds.Add(ItemId.ToString("N"));
        _harness.Config.Configuration.PlaysAsUserId = scoped ? Own.ToString("N") : string.Empty;

        var result = _harness.PeerRoutes().Lookup(new PeerLookupRequest { Path = "/m/Film.mkv" }, _harness.UserManager, _harness.Library);

        var body = Assert.IsType<PeerLookupResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((found, found ? ItemId.ToString("N") : null, found ? "Movie" : null), (body.Found, body.ItemId, body.ItemType));
    }

    /// <summary>
    /// A Stamp request without a body or a list, with a null key, or with too many keys is refused with 400.
    /// True: a malformed request reads nothing.
    /// False: a huge key list would be run against the table.
    /// </summary>
    [Theory]
    [InlineData("no-body")]
    [InlineData("no-keys")]
    [InlineData("null-key")]
    [InlineData("too-many")]
    public void Versions_MalformedRequest_Answers400(string scenario)
    {
        var request = scenario switch
        {
            "no-body" => null,
            "no-keys" => new VersionsRequest { Keys = null! },
            "null-key" => new VersionsRequest { Keys = { "a", null! } },
            _ => new VersionsRequest { Keys = Enumerable.Range(0, HintProtocol.MaxHintsPerRequest + 1).Select(i => i.ToString()).ToList() }
        };

        var result = _harness.PeerRoutes().Versions(request!);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    /// <summary>
    /// A full caller reads the Stamp of each key that has one, in the kind it asked for.
    /// True: keys with no Stamp, and Stamps of another kind, are left out.
    /// False: a caller would settle a conflict against the wrong object's Stamp.
    /// </summary>
    [Fact]
    public void Versions_FullCaller_ReadsTheStampsOfTheKeysThatHaveOne()
    {
        Stamp(HintKind.Metadata, "a");
        Stamp(HintKind.Metadata, "b");
        Stamp(HintKind.People, "c");

        var result = _harness.PeerRoutes().Versions(new VersionsRequest { Kind = HintKind.Metadata, Keys = { "a", "c", "missing" } });

        var body = Assert.IsType<VersionsResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("a", Assert.Single(body.Items).Key);
    }

    /// <summary>
    /// A connection held to a Plays as user reads the Stamps of the keys it asks for, since no kind belongs to one user.
    /// True: such a connection settles Metadata conflicts like any other caller.
    /// False: it would never learn a Stamp and every conflict would stay open.
    /// </summary>
    [Fact]
    public void Versions_ScopedCaller_ReadsTheKeysItAsksFor()
    {
        Stamp(HintKind.Metadata, "a");
        Stamp(HintKind.Metadata, "b");

        _harness.Config.Configuration.PlaysAsUserId = Own.ToString("N");

        var result = _harness.PeerRoutes().Versions(new VersionsRequest { Kind = HintKind.Metadata, Keys = { "a", "b", "not-a-key" } });

        var body = Assert.IsType<VersionsResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(new[] { "a", "b" }, body.Items.Select(v => v.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Every peer route skips Jellyfin's sign in only to take the signature check, and keeps a body size limit.
    /// True: no route under Zooid/Peer can be reached without a request an accepted connection signed.
    /// False: a peer route would be open to any caller that can reach the server.
    /// </summary>
    [Fact]
    public void Controller_Always_CarriesTheSignatureCheck()
    {
        var controller = typeof(PeerController);

        Assert.NotNull(controller.GetCustomAttribute<ZooidSignedAttribute>());
        Assert.NotNull(controller.GetCustomAttribute<ApiControllerAttribute>());
        Assert.NotNull(controller.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("Zooid/Peer", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.NotNull(controller.GetCustomAttribute<RequestSizeLimitAttribute>());
        Assert.Equal(4L * 1024 * 1024, PeerController.MaxRequestBytes);
    }

    /// <summary>
    /// Each route answers its own verb and path, and every route but Capabilities checks the caller's protocol.
    /// True: a peer on another protocol can still read Capabilities to learn why, and nothing else.
    /// False: a mismatched peer would exchange data this server cannot read, or could not learn the mismatch.
    /// </summary>
    [Theory]
    [InlineData(nameof(PeerController.GetCapabilities), "GET", "Capabilities", false)]
    [InlineData(nameof(PeerController.Queue), "POST", "Queue", true)]
    [InlineData(nameof(PeerController.Complete), "POST", "Complete", true)]
    [InlineData(nameof(PeerController.Status), "GET", "Status", true)]
    [InlineData(nameof(PeerController.Interest), "GET", "Interest", true)]
    [InlineData(nameof(PeerController.Vouch), "GET", "Vouch", true)]
    [InlineData(nameof(PeerController.Lookup), "POST", "Lookup", true)]
    [InlineData(nameof(PeerController.Versions), "POST", "Versions", true)]
    public void Route_CarriesItsVerbPathAndProtocolCheck(string action, string verb, string template, bool checksProtocol)
    {
        var method = ControllerRouteAssert.Route(typeof(PeerController), action, verb, template);

        Assert.Equal(checksProtocol, method.GetCustomAttribute<RequireCompatibleProtocolAttribute>() is not null);
    }

    private static SyncHint Hint(string id) => new()
    {
        HintId = PeerId + ":" + id,
        OriginServerId = PeerId,
        Kind = HintKind.Metadata,
        Key = "key-" + id,
        ItemPath = "/elsewhere/" + id + ".mkv",
        VersionServerId = PeerId,
        VersionTimestamp = DateTime.UtcNow.AddMinutes(-1)
    };

    private PeerController ConnectedRoutes(ServerMode mode = ServerMode.Sync)
    {
        _harness.AddPeer(mode);
        return _harness.PeerRoutes();
    }

    private void Stamp(HintKind kind, string key)
        => _harness.Versions.Set(new ObjectVersion { Kind = kind, Key = key, ServerId = PeerId, Timestamp = DateTime.UtcNow });

    private void Receive(string origin, string id)
        => _harness.Inbound.Enqueue(new InboundHint { HintId = origin + ":" + id, OriginServerId = origin, Kind = HintKind.Metadata, Key = "key-" + id, VersionServerId = origin, VersionTimestamp = DateTime.UtcNow.AddMinutes(-1), ReceivedAt = DateTime.UtcNow, NextAttempt = DateTime.UtcNow });

    /// <summary>
    /// The conversion feature is offered only while it is turned on here.
    /// True: a peer asks for converted files only from a server that makes them.
    /// False: peers would wait for files this server never converts.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetCapabilities_Convert_FollowsTheSetting(bool on)
    {
        _harness.Config.Configuration.ConvertDownloads = on;

        var body = Assert.IsType<PeerCapabilities>(Assert.IsType<OkObjectResult>(_harness.PeerRoutes().GetCapabilities().Result).Value);

        Assert.Equal(on, body.Features.Contains("Convert"));
    }
}
