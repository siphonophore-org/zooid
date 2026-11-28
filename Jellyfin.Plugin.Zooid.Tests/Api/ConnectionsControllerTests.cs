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
    private readonly ControllerTestHarness _harness = new();

    /// <inheritdoc />
    public void Dispose()
    {
        _network.Dispose();
        _harness.Dispose();
    }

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

    private static Siphonophore.Stolon.PagedResult<ConnectionListRow> Page(ActionResult<Siphonophore.Stolon.PagedResult<ConnectionListRow>> result)
        => Assert.IsType<Siphonophore.Stolon.PagedResult<ConnectionListRow>>(Assert.IsType<OkObjectResult>(result.Result).Value);

    /// <summary>
    /// Builds the controller over one simulated server, on the network's clock.
    /// </summary>
    private ConnectionsController Controller(ConnectNode node)
        => new(node.Identity, node.Store, node.Book, node.Joins, node.Introductions, node.Config, node.Keys, _network.Clock, Rows());

    private ConnectionRows Rows()
        => new(_harness.Content, _harness.Metadata, _harness.People, _harness.Outbound, _harness.Inbound, _harness.Library, NullLogger<ConnectionRows>.Instance);
}
