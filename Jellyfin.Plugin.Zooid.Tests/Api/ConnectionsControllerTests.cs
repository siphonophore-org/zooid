using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The Connections page's routes answer every outcome in the same shape, and list what they made.
/// </summary>
public sealed class ConnectionsControllerTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// A code this server cannot make answers 200 with the reason in the outcome, as the other routes do.
    /// True: the page reads every route's answer from one shape and shows the reason.
    /// False: the page would get a bare 400 and show a generic error.
    /// </summary>
    [Fact]
    public void MakeCode_NoServerUrl_AnswersReasonInOutcome()
    {
        var node = _network.Add("a");
        node.Config.Configuration.OwnUrls.Clear();

        var result = Controller(node).MakeCode(new NewCodeRequest(null, true));

        var outcome = Assert.IsType<ConnectResult>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(400, outcome.Status);
        Assert.False(string.IsNullOrEmpty(outcome.Message));
    }

    /// <summary>
    /// A code made from the page answers with the code and shows among the open codes until it expires.
    /// True: the page can show the code to copy and list it to withdraw.
    /// False: a made code could not be handed over or withdrawn.
    /// </summary>
    [Fact]
    public void MakeCode_WithServerUrl_ListsTheOpenCodeUntilItExpires()
    {
        var node = _network.Add("a");
        var controller = Controller(node);

        var outcome = Assert.IsType<ConnectResult>(Assert.IsType<OkObjectResult>(controller.MakeCode(new NewCodeRequest(null, false)).Result).Value);
        var overview = Assert.IsType<ConnectionsOverview>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value);

        Assert.Equal(200, outcome.Status);
        Assert.False(string.IsNullOrEmpty(outcome.Message));
        var code = Assert.Single(overview.Codes);
        Assert.False(code.AcceptOnUse);
        Assert.False(code.Used);
        _network.Clock.Advance(TimeSpan.FromDays(30));
        Assert.Empty(Assert.IsType<ConnectionsOverview>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value).Codes);
    }

    /// <summary>
    /// Each connection in the overview carries the address it last called from and whether the lock refused it.
    /// True: the editor can show the address to lock to.
    /// False: an admin would have to guess the other server's address.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Get_Connection_CarriesLastCaller()
    {
        var (a, b) = await ConnectedAsync();
        var controller = Controller(a);
        Assert.Equal(string.Empty, Single(controller).LastCallerAddress);

        a.Lock.Note(b.ServerId, System.Net.IPAddress.Parse("203.0.113.7"), refused: true);

        var row = Single(controller);
        Assert.Equal("203.0.113.7", row.LastCallerAddress);
        Assert.True(row.LastCallRefused);
        Assert.Equal(_network.Clock.GetUtcNow().ToUnixTimeSeconds(), row.LastCalledUnix);
    }

    private static ConnectionRow Single(ConnectionsController controller)
        => Assert.Single(Assert.IsType<ConnectionsOverview>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value).Connections);

    /// <summary>
    /// The rows hold the connections in rank order, then what waits here, the joins this server started, and the blocked servers, and filter and search narrow them.
    /// True: the page lists every server it knows of in one table, and its filters find each kind.
    /// False: a waiting join or a blocked server would be missing from the page, or a filter would show the wrong rows.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Rows_EveryKind_InOrderAndFiltered()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var c = _network.Add("c");
        var d = _network.Add("d");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: true).Encode(), false, System.Threading.CancellationToken.None);
        await c.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: false).Encode(), false, System.Threading.CancellationToken.None);
        await a.Joins.JoinAsync(d.Joins.MakeCode(null, acceptOnUse: false).Encode(), false, System.Threading.CancellationToken.None);
        a.Config.Configuration.BlockedServerIds.Add(new string('z', 32));
        var controller = Controller(a);

        var all = Page(controller.Rows());
        var waiting = Page(controller.Rows(filter: "Waiting"));
        var found = Page(controller.Rows(search: "b"));

        Assert.Equal(new[] { "Connected", "Waiting", "Joining", "Blocked" }, all.Items.Select(r => r.State).ToArray());
        Assert.Equal(1, all.Items[0].Rank);
        Assert.Equal("Join", Assert.Single(waiting.Items).PendingKind);
        Assert.Equal(b.ServerId, Assert.Single(found.Items, r => r.State == "Connected").ServerId);
        Assert.Equal(2, Page(controller.Rows(skip: 1, take: 2)).Items.Count);
    }

    /// <summary>
    /// A waiting join accepts while its code is good and finishes on both sides, and one whose code ran out is refused and dropped.
    /// True: accepting a join always ends with both servers connected, or says why it cannot.
    /// False: a late accept would leave the connection on one side only, since the joiner can no longer finish.
    /// </summary>
    /// <param name="late">Whether the code runs out before the admin accepts.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async System.Threading.Tasks.Task Accept_Join_OnlyWhileItsCodeIsGood(bool late)
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: false).Encode(), false, System.Threading.CancellationToken.None);
        if (late)
        {
            _network.Clock.Advance(TimeSpan.FromDays(2));
        }

        var outcome = Assert.IsType<ConnectResult>(Assert.IsType<OkObjectResult>((await Controller(a).Accept(PendingKind.Join, b.ServerId, null, System.Threading.CancellationToken.None)).Result).Value);
        await b.Joins.RetryOutgoingAsync(System.Threading.CancellationToken.None);

        Assert.Equal(late ? 400 : 200, outcome.Status);
        Assert.Equal(!late, a.Book.Find(b.ServerId)?.Identity?.Accepted == true);
        Assert.Equal(!late, b.Book.Find(a.ServerId)?.Identity?.Accepted == true);
        Assert.Empty(a.Store.Load().Pending);
    }

    /// <summary>
    /// Disconnect tells the other server, so both drop the connection, and this server forgets its rows.
    /// True: a disconnect ends the connection on both servers, and the other one stops listing this one.
    /// False: the other server would keep this one as Connected and its calls would just be refused.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Disconnect_Connected_EndsItOnBothServers()
    {
        var (a, b) = await ConnectedAsync();
        var row = a.Harness.AddContent("item", serverKey: a.EntryFor(b)!.Key);

        var result = await Controller(a).Disconnect(b.ServerId);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(a.EntryFor(b));
        Assert.Null(b.EntryFor(a));
        Assert.Null(a.Harness.Content.GetBySourceItemId(row.SourceItemId));
        Assert.DoesNotContain(Page(Controller(b).Rows()).Items, r => r.ServerId == a.ServerId);
    }

    /// <summary>
    /// A server that cannot be reached never stops the disconnect here.
    /// True: an admin can always end a connection, even to a server that is gone.
    /// False: a dead server could never be disconnected.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Disconnect_PeerUnreachable_StillDisconnectsHere()
    {
        var (a, b) = await ConnectedAsync();
        _network.Down.Add(b.Name);

        var result = await Controller(a).Disconnect(b.ServerId);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(a.EntryFor(b));
        Assert.NotNull(b.EntryFor(a));
    }

    /// <summary>
    /// Disconnecting a server that is not a connection answers 404 and calls nobody.
    /// True: the page learns the connection was already gone.
    /// False: a stale row would read as disconnected, or a stranger would be called.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Disconnect_NotAConnection_NotFound()
    {
        var a = _network.Add("a");

        var result = await Controller(a).Disconnect(new string('z', 32));

        Assert.IsType<NotFoundResult>(result);
    }

    /// <summary>
    /// Block tells the other server before it blocks, so both drop the connection and this server lists it as blocked.
    /// True: a blocked server stops listing this one as Connected.
    /// False: the blocked server would keep a connection whose every call is refused.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Block_Connected_EndsItOnBothServers()
    {
        var (a, b) = await ConnectedAsync();

        var result = await Controller(a).Block(b.ServerId);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(a.EntryFor(b));
        Assert.Null(b.EntryFor(a));
        Assert.Contains(b.ServerId, a.Config.Configuration.BlockedServerIds);
    }

    /// <summary>
    /// A disconnect whose page request was dropped still ends the connection on both servers.
    /// True: a closed dialog or a proxy timeout cannot leave the connection here.
    /// False: the dropped request would cancel the call and skip the disconnect.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Disconnect_RequestAborted_StillDisconnects()
    {
        var (a, b) = await ConnectedAsync();

        var result = await Aborted(Controller(a)).Disconnect(b.ServerId);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(a.EntryFor(b));
        Assert.Null(b.EntryFor(a));
    }

    /// <summary>
    /// Blocking and unblocking put a new list in place and leave the old one as it was.
    /// True: a signed request that reads the list at that moment reads a whole list.
    /// False: the list changes under the reader, which fails its request.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Block_ReplacesTheList()
    {
        var a = _network.Add("a");
        var id = new string('z', 32);
        var before = a.Config.Configuration.BlockedServerIds;

        await Controller(a).Block(id);
        var blocked = a.Config.Configuration.BlockedServerIds;
        await Controller(a).Block(id, false);

        Assert.Empty(before);
        Assert.Equal(new[] { id }, blocked);
        Assert.Empty(a.Config.Configuration.BlockedServerIds);
    }

    /// <summary>
    /// Block saves the block before it tells the other server.
    /// True: the block holds even when the call to the other server never comes back.
    /// False: a call that fails or hangs could leave the server unblocked.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Block_SavesBlockBeforeTelling()
    {
        var (a, b) = await ConnectedAsync();
        bool? blockedWhenTold = null;
        _network.Delivering = _ => blockedWhenTold = a.Config.Configuration.BlockedServerIds.Contains(b.ServerId);

        await Controller(a).Block(b.ServerId);

        Assert.True(blockedWhenTold);
    }

    /// <summary>
    /// A block whose page request was dropped and whose call to the other server was cancelled still blocks and disconnects.
    /// True: the block and the local disconnect always happen.
    /// False: a cancelled call would leave the server connected and unblocked.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Block_RequestAbortedAndTellCancelled_StillBlocksAndDisconnects()
    {
        var (a, b) = await ConnectedAsync();
        _network.Delivering = _ => throw new OperationCanceledException();

        var result = await Aborted(Controller(a)).Block(b.ServerId);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(a.EntryFor(b));
        Assert.Contains(b.ServerId, a.Config.Configuration.BlockedServerIds);
    }

    /// <summary>
    /// A block whose call to the other server fails still blocks and disconnects.
    /// True: a server that is gone can still be blocked.
    /// False: an unreachable server could never be blocked.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Block_PeerUnreachable_StillBlocksAndDisconnects()
    {
        var (a, b) = await ConnectedAsync();
        _network.Down.Add(b.Name);

        var result = await Controller(a).Block(b.ServerId);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(a.EntryFor(b));
        Assert.Contains(b.ServerId, a.Config.Configuration.BlockedServerIds);
    }

    private static ConnectionsController Aborted(ConnectionsController controller)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestAborted = new System.Threading.CancellationToken(true) };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private async System.Threading.Tasks.Task<(ConnectNode A, ConnectNode B)> ConnectedAsync()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: true).Encode(), false, System.Threading.CancellationToken.None);
        return (a, b);
    }

    private static Siphonophore.Stolon.PagedResult<ConnectionListRow> Page(ActionResult<Siphonophore.Stolon.PagedResult<ConnectionListRow>> result)
        => Assert.IsType<Siphonophore.Stolon.PagedResult<ConnectionListRow>>(Assert.IsType<OkObjectResult>(result.Result).Value);

    /// <summary>
    /// Builds the controller over one simulated server, on the network's clock.
    /// </summary>
    private ConnectionsController Controller(ConnectNode node)
        => new(node.Identity, node.Store, node.Book, node.Joins, node.Introductions, node.Config, node.Keys, _network.Clock, node.Disconnects, node.Lock);
}
