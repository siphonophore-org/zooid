using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Mvc;
using Siphonophore.Stolon;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The Change queue routes show both queues as stored, act only on the rows named, and judge a connected server entry by what its Zooid answers.
/// </summary>
public sealed class HintsControllerTests : IDisposable
{
    private static readonly Guid ItemId = Guid.Parse("11111111111111111111111111111111");

    private readonly ControllerTestHarness _harness = new();
    private PeerCapabilities? _capabilities = new() { PluginVersion = "0.0.0-test", ProtocolVersion = HintProtocol.ProtocolVersion, MinProtocolVersion = HintProtocol.MinProtocolVersion, Accepts = Enum.GetNames<HintKind>().ToList() };

    /// <summary>
    /// Initializes a new instance of the <see cref="HintsControllerTests"/> class, with a connected peer whose Zooid a test shapes.
    /// </summary>
    public HintsControllerTests()
    {
        _harness.Peer = request => request.RequestUri!.AbsolutePath switch
        {
            "/Zooid/Peer/Capabilities" => _capabilities is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : ControllerTestHarness.Json(JsonSerializer.Serialize(_capabilities)),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// A check of an entry that is unknown or not connected says so and calls nothing.
    /// True: the page hears that the server must be connected first.
    /// False: an entry this server never connected to would be called unsigned.
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("unknown", false)]
    [InlineData("peer", true)]
    public async Task CheckPeer_EntryNotConnected_SaysSoWithoutCalling(string? serverKey, bool addUnconnected)
    {
        if (addUnconnected)
        {
            _harness.AddPeer().Identity!.Accepted = false;
        }

        var result = await Check(new TestConnectionRequest { ServerKey = serverKey });

        Assert.Equal((false, "The server is not configured."), (result.Reachable, result.Message));
        Assert.Empty(_harness.Clients.Created);
    }

    /// <summary>
    /// The client is built for the saved entry, and a refusal from the factory is reported with its reason.
    /// True: the check always calls the entry as saved, and the page shows why it could not.
    /// False: the check could call an address the entry does not hold.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("that address is not allowed")]
    public async Task CheckPeer_Client_IsBuiltForTheEntryOrRefusedWithTheReason(string? refusal)
    {
        var entry = _harness.AddPeer();
        _harness.Clients.Refusal = refusal;

        var result = await Check(Request("Pull"));

        Assert.Same(entry, Assert.Single(_harness.Clients.Created));
        Assert.Equal(refusal is null, result.Reachable);
        if (refusal is not null)
        {
            Assert.Equal(refusal, result.Message);
        }
    }

    /// <summary>
    /// A server that cannot be reached is reported as not reachable.
    /// True: the page shows the server is down.
    /// False: a dead server would look like one without Zooid.
    /// </summary>
    [Fact]
    public async Task CheckPeer_ServerCannotBeReached_IsNotReachable()
    {
        _harness.AddPeer();
        _harness.Peer = _ => throw new HttpRequestException("connection refused");

        var result = await Check(Request("Pull"));

        Assert.False(result.Reachable);
        Assert.Contains("connection refused", result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A server without Zooid's routes is a warning for Pull and an error for Push and Sync, and any other Direction is read as Pull.
    /// True: the operator learns the other server cannot take changes before relying on it.
    /// False: a Push entry would be saved against a server that can never take its changes.
    /// </summary>
    [Theory]
    [InlineData("Pull", "warn")]
    [InlineData(null, "warn")]
    [InlineData("Whatever", "warn")]
    [InlineData("Push", "error")]
    [InlineData("push", "error")]
    [InlineData("SYNC", "error")]
    public async Task CheckPeer_NoZooidThere_WarnsForPullAndRefusesTheRest(string? mode, string severity)
    {
        _harness.AddPeer();
        _capabilities = null;

        var result = await Check(Request(mode));

        Assert.Equal((true, false, severity), (result.Reachable, result.HasPlugin, result.Severity));
        Assert.Contains("not installed", result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A Zooid that refuses the signed call is reported as reachable with its status.
    /// True: the operator learns the other server does not accept this connection.
    /// False: a refused connection would look like a missing plugin or a dead server.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task CheckPeer_ZooidRefusesTheConnection_SaysSo(HttpStatusCode status)
    {
        _harness.AddPeer();
        _harness.Peer = _ => new HttpResponseMessage(status);

        var result = await Check(Request("Pull"));

        Assert.Equal((true, false), (result.Reachable, result.HasPlugin));
        Assert.Contains("refused this call", result.Message, StringComparison.Ordinal);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A Zooid whose protocol does not overlap this one's is an error marked incompatible.
    /// True: the page tells the operator to update before the entry is saved.
    /// False: an entry would be saved against a server whose hints are all refused.
    /// </summary>
    [Fact]
    public async Task CheckPeer_ProtocolDoesNotOverlap_IsIncompatible()
    {
        _harness.AddPeer();
        _capabilities!.ProtocolVersion = HintProtocol.ProtocolVersion + 5;
        _capabilities.MinProtocolVersion = HintProtocol.ProtocolVersion + 5;

        var result = await Check(Request("Sync"));

        Assert.Equal((true, true, "error"), (result.HasPlugin, result.Incompatible, result.Severity));
        Assert.StartsWith("Connected, but ", result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A compatible Zooid is ready, named by its entry, with its ID and version.
    /// True: the page shows the server is connected and what it runs.
    /// False: a working connection would show as failed.
    /// </summary>
    [Fact]
    public async Task CheckPeer_Compatible_IsReady()
    {
        var entry = _harness.AddPeer();
        _capabilities!.ServerId = ControllerTestHarness.PeerId;

        var result = await Check(Request("Pull"));

        Assert.Equal((true, true, false, "ok"), (result.Reachable, result.HasPlugin, result.Incompatible, result.Severity));
        Assert.Equal((entry.DisplayName, ControllerTestHarness.PeerId, "0.0.0-test"), (result.ServerName, result.ServerId, result.PluginVersion));
        Assert.Equal(new[] { "/Zooid/Peer/Capabilities" }, _harness.PeerPaths);
    }

    /// <summary>
    /// A clock more than thirty seconds off turns a ready verdict into a warning, and one within it does not.
    /// True: the operator is told to fix the clocks before edits are settled the wrong way round.
    /// False: two servers minutes apart would be shown as ready with no caveat.
    /// </summary>
    [Theory]
    [InlineData(0, "ok", false)]
    [InlineData(-600, "warn", true)]
    [InlineData(600, "warn", true)]
    public async Task CheckPeer_ClockSkew_WarnsOnlyPastTheLimit(int peerClockOffsetSeconds, string severity, bool clockRow)
    {
        _harness.AddPeer();
        _capabilities!.ServerTime = DateTime.UtcNow.AddSeconds(peerClockOffsetSeconds);

        var result = await Check(Request("Sync"));

        Assert.Equal(severity, result.Severity);
        Assert.InRange(result.ClockSkewSeconds, Math.Abs(peerClockOffsetSeconds), Math.Abs(peerClockOffsetSeconds) + 30);
        Assert.Equal(clockRow, result.Details.Any(d => d.Title == "Clocks"));
        Assert.Equal(clockRow, result.Message.Contains("NTP", StringComparison.Ordinal));
    }

    /// <summary>
    /// What the other server applies is listed in words for Push and Sync, with a badge for all, some, or none.
    /// True: the operator sees which kinds of change the other server takes from this one.
    /// False: a server with every module off would look like it applies everything.
    /// </summary>
    [Theory]
    [InlineData("Metadata,People", "It applies metadata and people from this server.", "limited")]
    [InlineData("Content", "It applies files from this server.", "limited")]
    [InlineData("", "Every module is off there, so it applies no changes from this server.", "no")]
    public async Task CheckPeer_Accepts_AreListedInWords(string accepts, string expected, string state)
    {
        _harness.AddPeer();
        _capabilities!.Accepts = accepts.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

        var result = await Check(Request("Sync"));

        var applies = Assert.Single(result.Details, d => d.Title == "What it applies from this server");
        Assert.Contains(expected, result.Message, StringComparison.Ordinal);
        Assert.Equal(state, applies.State);
        Assert.Equal(_capabilities.Accepts, result.Accepts);
    }

    /// <summary>
    /// A Pull entry says nothing of what the other server applies.
    /// True: the verdict stays about what this server pulls.
    /// False: a Pull entry would carry a line about changes it never sends.
    /// </summary>
    [Fact]
    public async Task CheckPeer_Pull_LeavesOutWhatThePeerApplies()
    {
        _harness.AddPeer();

        var result = await Check(Request("Pull"));

        Assert.DoesNotContain(result.Details, d => d.Title == "What it applies from this server");
    }

    /// <summary>
    /// A check without a body throws.
    /// True: a missing body is a programming fault, not a server to check.
    /// False: a missing body would be read as an entry with no key.
    /// </summary>
    [Fact]
    public async Task CheckPeer_NullRequest_Throws()
    {
        var (controller, _) = _harness.Hints();

        await Assert.ThrowsAsync<ArgumentNullException>(() => controller.CheckPeer(null!, CancellationToken.None));
    }

    /// <summary>
    /// An empty queue reads as zeroes with a line for each server hints go to.
    /// True: the Change queue tab shows each Push or Sync server, idle.
    /// False: the tab would fail on an empty queue, or list servers that are only pulled from.
    /// </summary>
    [Fact]
    public void Get_EmptyQueues_AnswersZeroesAndThePushServers()
    {
        _harness.AddPeer(ServerMode.Push, "push");
        _harness.AddPeer(ServerMode.Pull, "pull");
        _harness.AddPeer(ServerMode.Sync, "sync");

        var overview = Overview();

        Assert.Equal((0, 0, null, 0, 0), (overview.Pending, overview.Unmatched, overview.LastUnmatched, overview.InboundCount, overview.InboundFailingCount));
        Assert.Empty(overview.OutboundCounts);
        Assert.Equal(0, Rows().TotalCount);
        Assert.Equal(new[] { "push", "sync" }, overview.Peers.Select(p => p.Key).ToArray());
        Assert.All(overview.Peers, p => Assert.Equal(("Peer", null, null, null), (p.Name, p.LastAttempt, p.PausedUntil, p.Reason)));
    }

    /// <summary>
    /// An outbound row is shown with its peer's name as its destination, its state counted, and the title of the item it is about.
    /// True: the table names the film and the server each row is owed to.
    /// False: rows would show bare IDs and keys.
    /// </summary>
    [Fact]
    public void Rows_OutboundRows_CarryThePeerNameAndTheItemsTitle()
    {
        _harness.AddPeer(ServerMode.Push);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), _ => new Movie { Id = ItemId, Name = "Film", ProductionYear = 2020 });
        Enqueue("peer", "a", ItemId.ToString("N"));
        Enqueue("removed-entry", "b", itemId: null, userName: "alice");
        Fail(_harness.Outbound.GetAll().Single(r => r.Key == "b"));

        var overview = Overview();
        var rows = Rows().Items;

        var known = Assert.Single(rows, r => r.Title == "Film");
        var orphan = Assert.Single(rows, r => r.Title == "alice");
        Assert.Equal(("2020", "Movie", "Peer", "peer", "Pending"), (known.Subtitle, known.ItemType, known.PeerName, known.Destination, known.Status));
        Assert.Equal((null, "removed-entry", "removed-entry", "Failed", "refused"), (orphan.Subtitle, orphan.PeerName, orphan.Destination, orphan.Status, orphan.LastError));
        Assert.Equal(("Outbound", true), (known.Lane, known.RowId > 0));
        Assert.Equal((1, 1), (overview.OutboundCounts["Pending"], overview.OutboundCounts["Failed"]));
    }

    /// <summary>
    /// A row's title follows the kind of item, with an episode under its series and no year repeated.
    /// True: an episode reads as its series with the episode below, and a film titled with its year shows the year once.
    /// False: every episode of a series would look the same, or a year would be shown twice.
    /// </summary>
    [Theory]
    [InlineData("episode", "Show", "Pilot")]
    [InlineData("season", "Show", "Season 1")]
    [InlineData("titled-with-year", "Film (2020)", null)]
    [InlineData("no-year", "Film", null)]
    public void Rows_OutboundRow_TitleFollowsTheItem(string kind, string title, string? subtitle)
    {
        BaseItem item = kind switch
        {
            "episode" => new Episode { Id = ItemId, Name = "Pilot", SeriesName = "Show" },
            "season" => new Season { Id = ItemId, Name = "Season 1", SeriesName = "Show" },
            "titled-with-year" => new Movie { Id = ItemId, Name = "Film (2020)", ProductionYear = 2020 },
            _ => new Movie { Id = ItemId, Name = "Film" }
        };
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), _ => item);
        Enqueue("peer", "a", ItemId.ToString("N"));

        var row = Assert.Single(Rows().Items);

        Assert.Equal((title, subtitle), (row.Title, row.Subtitle));
    }

    /// <summary>
    /// Inbound rows are listed as Received for this server, and counted, with the failing ones counted apart.
    /// True: the table shows what peers sent and how much of it is failing.
    /// False: a failing apply would be hidden among waiting rows.
    /// </summary>
    [Fact]
    public void Rows_InboundRows_AreListedAndTheFailingCounted()
    {
        Receive("1");
        Receive("2");
        _harness.Inbound.Defer(_harness.Inbound.GetAll().First(), DateTime.UtcNow.AddHours(1), "the source refused");

        var overview = Overview();

        var rows = Rows().Items;
        Assert.Equal((2, 2, 1), (rows.Count, overview.InboundCount, overview.InboundFailingCount));
        Assert.All(rows, r => Assert.Equal(("Inbound", "Received", QueueRow.LocalDestination), (r.Lane, r.Status, r.Destination)));
    }

    /// <summary>
    /// The destination filter keeps the rows going to one place, Local keeps the received rows, and the status
    /// filter and the search narrow them further.
    /// True: the table's Destination and Status selects and search each narrow it to what they name.
    /// False: a filter would let other rows through, or hide the rows it names.
    /// </summary>
    [Fact]
    public void Rows_Filters_NarrowByDestinationStatusAndSearch()
    {
        _harness.AddPeer(ServerMode.Push);
        Enqueue("peer", "a", itemId: null, userName: "alice");
        Enqueue("peer", "b", itemId: null, userName: "bob");
        Enqueue("other", "c", itemId: null, userName: "carol");
        Fail(_harness.Outbound.GetAll().Single(r => r.Key == "b"));
        Receive("1");

        Assert.Equal(4, Rows().TotalCount);
        Assert.Equal(new[] { "alice", "bob" }, Rows(filter: "peer").Items.Select(r => r.Title).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("key-1", Assert.Single(Rows(filter: "local").Items).Title);
        Assert.Equal("bob", Assert.Single(Rows(filter: "peer", filter2: "Failed").Items).Title);
        Assert.Equal("carol", Assert.Single(Rows(search: "CAR").Items).Title);
        Assert.Equal(4, Rows(filter: "all", filter2: "all").TotalCount);
    }

    /// <summary>
    /// A page of rows holds at most take rows from skip on, and counts every row.
    /// True: the table pages through a long queue and knows its length.
    /// False: a long queue would be cut short or repeat rows.
    /// </summary>
    [Fact]
    public void Rows_Paging_TakesAPageAndCountsAll()
    {
        _harness.AddPeer(ServerMode.Push);
        for (var i = 0; i < 5; i++)
        {
            Enqueue("peer", "k" + i, itemId: null, userName: "u" + i);
        }

        var page = Rows(skip: 2, take: 2);

        Assert.Equal((5, 2), (page.TotalCount, page.Items.Count));
        Assert.Equal(5, Rows(skip: -3, take: 0).TotalCount);
    }

    /// <summary>
    /// A Stamp lookup without the IDs its kind needs answers 400.
    /// True: the page hears that the lookup was malformed.
    /// False: a lookup with a missing or malformed ID would read some other object's Stamp.
    /// </summary>
    [Theory]
    [InlineData(HintKind.Metadata, "not-an-id", null)]
    [InlineData(HintKind.Content, null, null)]
    [InlineData(HintKind.People, "11111111111111111111111111111111", " ")]
    [InlineData((HintKind)999, "11111111111111111111111111111111", "name")]
    public void GetVersion_IdsForTheKindMissing_Answers400(HintKind kind, string? itemId, string? name)
    {
        var (controller, _) = _harness.Hints();

        var result = controller.GetVersion(kind, itemId, name);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    /// <summary>
    /// An object nobody has edited answers 204.
    /// True: the page shows no Stamp.
    /// False: an unedited object would be shown as edited by an unnamed server.
    /// </summary>
    [Fact]
    public void GetVersion_NoStampRecorded_Answers204()
    {
        var (controller, _) = _harness.Hints();

        var result = controller.GetVersion(HintKind.Metadata, ItemId.ToString("N"));

        Assert.IsType<NoContentResult>(result.Result);
    }

    /// <summary>
    /// A Stamp names the server that made the edit, as this server, a listed server, or a bare ID.
    /// True: the page shows who last edited the object, by name where it knows one.
    /// False: an edit made here would be credited to another server, or a known server shown as an ID.
    /// </summary>
    [Theory]
    [InlineData("this", "This server", true)]
    [InlineData("THIS", "This server", true)]
    [InlineData(ControllerTestHarness.PeerId, "Peer", false)]
    [InlineData("ffffffffffffffffffffffffffffffff", "ffffffffffffffffffffffffffffffff", false)]
    public void GetVersion_Stamp_NamesTheServerThatEdited(string named, string serverName, bool isThisServer)
    {
        var serverId = named switch
        {
            "this" => _harness.Identity.ServerId(),
            "THIS" => _harness.Identity.ServerId().ToUpperInvariant(),
            _ => named
        };
        _harness.AddPeer();
        var at = new DateTime(2026, 6, 7, 8, 9, 10, DateTimeKind.Utc);
        _harness.Versions.Set(new ObjectVersion { Kind = HintKind.Metadata, Key = HintProtocol.MetadataKey(ItemId), ServerId = serverId, Timestamp = at });
        var (controller, _) = _harness.Hints();

        var result = controller.GetVersion(HintKind.Metadata, ItemId.ToString("D"));

        var stamp = Assert.IsType<ObjectVersionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((serverId, serverName, isThisServer, at), (stamp.ServerId, stamp.ServerName, stamp.IsThisServer, stamp.Timestamp.ToUniversalTime()));
    }

    /// <summary>
    /// Each kind reads the Stamp stored under its own key.
    /// True: a Metadata or Content lookup needs the item, and a People lookup the name in any case.
    /// False: a lookup would read another kind's Stamp, or miss one over letter case.
    /// </summary>
    [Theory]
    [InlineData(HintKind.Metadata)]
    [InlineData(HintKind.People)]
    [InlineData(HintKind.Content)]
    public void GetVersion_EachKind_ReadsItsOwnKey(HintKind kind)
    {
        var key = kind switch
        {
            HintKind.People => HintProtocol.PeopleKey("Some Actor"),
            _ => HintProtocol.MetadataKey(ItemId)
        };
        _harness.Versions.Set(new ObjectVersion { Kind = kind, Key = key, ServerId = "someone", Timestamp = DateTime.UtcNow });
        var (controller, _) = _harness.Hints();

        var result = controller.GetVersion(kind, ItemId.ToString("N"), " some actor ");

        Assert.Equal("someone", Assert.IsType<ObjectVersionDto>(Assert.IsType<OkObjectResult>(result.Result).Value).ServerId);
    }

    /// <summary>
    /// Run and the unmatched dismissal answer 204 on an idle queue.
    /// True: the buttons work when there is nothing to do.
    /// False: pressing Run on an empty queue would show an error.
    /// </summary>
    [Fact]
    public async Task RunAndDismissUnmatched_IdleQueue_Answer204()
    {
        var (controller, observer) = _harness.Hints();

        var ran = await controller.Run(CancellationToken.None);
        var dismissed = controller.DismissUnmatched();

        Assert.IsType<NoContentResult>(ran);
        Assert.IsType<NoContentResult>(dismissed);
        Assert.Equal(0, observer.UnmatchedCount);
    }

    /// <summary>
    /// Run on a cancelled request stops.
    /// True: the cancellation reaches the caller.
    /// False: a pass would run on after the operator left the page.
    /// </summary>
    [Fact]
    public async Task Run_Cancelled_Throws()
    {
        var (controller, _) = _harness.Hints();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Run(new CancellationToken(canceled: true)));
    }

    /// <summary>
    /// Retry puts every failed row back and runs a pass each way, and reports how many went back.
    /// True: a failed outbound row is delivered again and a failing inbound row is applied again, at once.
    /// False: Retry would only reset counters and leave the rows waiting for the schedule.
    /// </summary>
    [Fact]
    public async Task RetryFailed_FailedRowsBothWays_PutsThemBackAndRunsBothPasses()
    {
        Enqueue("removed-entry", "a", null);
        Fail(_harness.Outbound.GetAll().Single());
        Receive("1");
        _harness.Inbound.Defer(_harness.Inbound.GetAll().Single(), DateTime.UtcNow.AddHours(1), "the source refused");
        var (controller, _) = _harness.Hints();

        var result = await controller.RetryFailed(CancellationToken.None);

        Assert.Equal((2, 1, 1), (Read(result, "Retried"), Read(result, "Outbound"), Read(result, "Inbound")));
        Assert.Empty(_harness.Outbound.GetAll());
        Assert.Equal(1, Assert.Single(_harness.Inbound.GetAll()).Attempts);
    }

    /// <summary>
    /// Retry with nothing failed reports zero and runs no pass.
    /// True: rows that are only waiting are left to their schedule.
    /// False: Retry would force a delivery and drop or resend rows that had not failed.
    /// </summary>
    [Fact]
    public async Task RetryFailed_NothingFailed_ReportsZeroAndLeavesWaitingRows()
    {
        Enqueue("removed-entry", "a", null);
        Receive("1");
        var (controller, _) = _harness.Hints();

        var result = await controller.RetryFailed(CancellationToken.None);

        Assert.Equal((0, 0, 0), (Read(result, "Retried"), Read(result, "Outbound"), Read(result, "Inbound")));
        Assert.Single(_harness.Outbound.GetAll());
        Assert.Equal(0, Assert.Single(_harness.Inbound.GetAll()).Attempts);
    }

    /// <summary>
    /// Dismissing the failed rows removes them both ways and leaves the rows that have not failed.
    /// True: the failed list is cleared, and waiting rows still go.
    /// False: clearing failures would empty the whole queue.
    /// </summary>
    [Fact]
    public void DismissFailed_MixedRows_RemovesOnlyTheFailed()
    {
        Enqueue("peer", "failed", null);
        Enqueue("peer", "waiting", null);
        Fail(_harness.Outbound.GetAll().Single(r => r.Key == "failed"));
        Receive("1");
        Receive("2");
        _harness.Inbound.Defer(_harness.Inbound.GetAll().First(r => r.HintId.EndsWith(":1", StringComparison.Ordinal)), DateTime.UtcNow.AddHours(1), "the source refused");
        var (controller, _) = _harness.Hints();

        var result = controller.DismissFailed();

        Assert.Equal((2, 1, 1), (Read(result, "Removed"), Read(result, "Outbound"), Read(result, "Inbound")));
        Assert.Equal("waiting", Assert.Single(_harness.Outbound.GetAll()).Key);
        Assert.EndsWith(":2", Assert.Single(_harness.Inbound.GetAll()).HintId, StringComparison.Ordinal);
    }

    /// <summary>
    /// Removing one row by ID removes that row and answers 204, and an ID that names no row answers 404.
    /// True: the operator discards exactly the row they picked.
    /// False: a stale ID would report success, or another row would go.
    /// </summary>
    [Fact]
    public void RemoveOutboundAndInbound_ByRowId_RemoveThatRowOr404()
    {
        Enqueue("peer", "a", null);
        Enqueue("peer", "b", null);
        Receive("1");
        Receive("2");
        var outbound = _harness.Outbound.GetAll().Single(r => r.Key == "a");
        var inbound = _harness.Inbound.GetAll().First();
        var (controller, _) = _harness.Hints();

        Assert.IsType<NoContentResult>(controller.RemoveOutbound(outbound.Id));
        Assert.IsType<NotFoundResult>(controller.RemoveOutbound(outbound.Id));
        Assert.IsType<NotFoundResult>(controller.RemoveOutbound(long.MaxValue));
        Assert.IsType<NoContentResult>(controller.RemoveInbound(inbound.Id));
        Assert.IsType<NotFoundResult>(controller.RemoveInbound(inbound.Id));
        Assert.IsType<NotFoundResult>(controller.RemoveInbound(-1));
        Assert.Equal("b", Assert.Single(_harness.Outbound.GetAll()).Key);
        Assert.NotEqual(inbound.Id, Assert.Single(_harness.Inbound.GetAll()).Id);
    }

    /// <summary>
    /// A dismissed inbound row is remembered as given up, so its sender stops waiting for it.
    /// True: the sender's status check hears the hint is finished.
    /// False: the sender would resend a hint the operator discarded.
    /// </summary>
    [Fact]
    public void RemoveInbound_DismissedRow_IsRememberedAsGivenUp()
    {
        Receive("1");
        var row = _harness.Inbound.GetAll().Single();
        var (controller, _) = _harness.Hints();

        controller.RemoveInbound(row.Id);

        var done = Assert.Single(_harness.InboundWorker.RecentlyCompleted);
        Assert.Equal((row.HintId, HintCode.GaveUp), (done.HintId, done.Code));
    }

    /// <summary>
    /// The controller refuses to be built without its parts.
    /// True: a missing service is named when the controller is built.
    /// False: the first route to use it would fail with a null reference.
    /// </summary>
    [Fact]
    public void Constructor_MissingArgument_Throws()
    {
        var h = _harness;
        var (_, observer) = h.Hints();

        Assert.Throws<ArgumentNullException>(() => new HintsController(null!, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, h.Config, h.Clients, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, null!, h.OutboundWorker, h.InboundWorker, observer, h.Config, h.Clients, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, null!, h.InboundWorker, observer, h.Config, h.Clients, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, null!, observer, h.Config, h.Clients, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, null!, h.Config, h.Clients, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, null!, h.Clients, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, h.Config, null!, h.Host, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, h.Config, h.Clients, null!, h.Identity, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, h.Config, h.Clients, h.Host, null!, h.Versions, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, h.Config, h.Clients, h.Host, h.Identity, null!, h.Library));
        Assert.Throws<ArgumentNullException>(() => new HintsController(h.Outbound, h.Inbound, h.OutboundWorker, h.InboundWorker, observer, h.Config, h.Clients, h.Host, h.Identity, h.Versions, null!));
    }

    /// <summary>
    /// Each Change queue route requires elevation and answers one verb at its own path under Zooid/Hints.
    /// True: only an administrator can read the queues, discard a row, or check a server.
    /// False: any signed in user could empty the queue or probe another server through this one.
    /// </summary>
    [Theory]
    [InlineData(nameof(HintsController.CheckPeer), "POST", "CheckPeer")]
    [InlineData(nameof(HintsController.Get), "GET", null)]
    [InlineData(nameof(HintsController.GetVersion), "GET", "Version")]
    [InlineData(nameof(HintsController.Run), "POST", "Run")]
    [InlineData(nameof(HintsController.DismissUnmatched), "DELETE", "Unmatched")]
    [InlineData(nameof(HintsController.RetryFailed), "POST", "Failed/Retry")]
    [InlineData(nameof(HintsController.DismissFailed), "DELETE", "Failed")]
    [InlineData(nameof(HintsController.RemoveOutbound), "DELETE", "Outbound/{id}")]
    [InlineData(nameof(HintsController.RemoveInbound), "DELETE", "Inbound/{id}")]
    public void Route_RequiresElevation(string action, string verb, string? template)
    {
        ControllerRouteAssert.Elevated(typeof(HintsController), action, verb, template);
        Assert.Equal("Zooid/Hints", Assert.Single(typeof(HintsController).GetCustomAttributes(typeof(RouteAttribute), true).Cast<RouteAttribute>()).Template);
    }

    private static TestConnectionRequest Request(string? mode) => new() { ServerKey = "peer", Mode = mode };

    private static int Read(ActionResult result, string property)
    {
        var body = Assert.IsType<OkObjectResult>(result).Value!;
        return (int)body.GetType().GetProperty(property)!.GetValue(body)!;
    }

    private async Task<PeerCheckResult> Check(TestConnectionRequest request)
    {
        var (controller, _) = _harness.Hints();
        var result = await controller.CheckPeer(request, CancellationToken.None);
        return result.Value ?? Assert.IsType<PeerCheckResult>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    private HintsOverview Overview()
    {
        var (controller, _) = _harness.Hints();
        return Assert.IsType<HintsOverview>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value);
    }

    private PagedResult<QueueRow> Rows(int skip = 0, int take = 50, string? search = null, string? filter = null, string? filter2 = null)
    {
        var (controller, _) = _harness.Hints();
        return Assert.IsType<PagedResult<QueueRow>>(Assert.IsType<OkObjectResult>(controller.Rows(skip, take, search, filter, filter2).Result).Value);
    }

    private void Enqueue(string peerKey, string key, string? itemId, string? userName = null)
        => _harness.Outbound.Enqueue(new OutboundHint { PeerKey = peerKey, Kind = HintKind.Metadata, Key = key, ItemId = itemId, UserName = userName, VersionServerId = "me", VersionTimestamp = DateTime.UtcNow.AddMinutes(-1) }, "me");

    private void Fail(OutboundHint row) => _harness.Outbound.MarkFailed(row, "refused");

    private void Receive(string id)
        => _harness.Inbound.Enqueue(new InboundHint { HintId = ControllerTestHarness.PeerId + ":" + id, OriginServerId = ControllerTestHarness.PeerId, Kind = HintKind.Metadata, Key = "key-" + id, VersionServerId = ControllerTestHarness.PeerId, VersionTimestamp = DateTime.UtcNow.AddMinutes(-1), ReceivedAt = DateTime.UtcNow, NextAttempt = DateTime.UtcNow.AddMinutes(-1) });
}
