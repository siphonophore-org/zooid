using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A join must connect two servers only through a genuine, unused, unexpired code, with both sides proving their keys.
/// </summary>
public sealed class JoinServiceTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// Using a code connects both servers with each other's identity.
    /// True: two admins can connect with one pasted code.
    /// False: no connection could be made.
    /// </summary>
    [Fact]
    public async Task Join_FreshCode_ConnectsBothSides()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var code = a.Joins.MakeCode(null, acceptOnUse: true).Encode();

        var outcome = await b.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.Equal(200, outcome.Status);
        Assert.True(a.Book.Find(b.ServerId)?.Identity?.Accepted);
        Assert.True(b.Book.Find(a.ServerId)?.Identity?.Accepted);
    }

    /// <summary>
    /// Each side may call the other at private addresses only as far as the join allowed it.
    /// True: a join over the internet never lets the host call into the joiner's private network.
    /// False: a public joiner could point the host at private addresses.
    /// </summary>
    [Fact]
    public async Task Join_PrivateFlag_FollowsEachSide()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var code = a.Joins.MakeCode(null, acceptOnUse: true).Encode();

        await b.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.False(a.Book.Find(b.ServerId)?.AllowPrivateNetwork);
        Assert.False(b.Book.Find(a.ServerId)?.AllowPrivateNetwork);
    }

    /// <summary>
    /// A server with no address of its own cannot join, and asks nothing of the other server.
    /// True: no connection is made that the other server could never call back.
    /// False: the host would keep a connection with no address.
    /// </summary>
    [Fact]
    public async Task Join_NoOwnAddress_Refused()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        b.Config.Configuration.OwnUrls.Clear();

        var outcome = await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: true).Encode(), false, CancellationToken.None);

        Assert.Equal(403, outcome.Status);
        Assert.Contains("Settings", ReasonText.English(outcome.Reason), System.StringComparison.Ordinal);
        Assert.Null(a.Book.Find(b.ServerId));
    }

    /// <summary>
    /// A code works for one server only.
    /// True: a leaked code cannot connect a second server.
    /// False: anyone holding an old code could join.
    /// </summary>
    [Fact]
    public async Task Join_UsedCode_RefusesAnotherServer()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var c = _network.Add("c");
        var code = a.Joins.MakeCode(null, true).Encode();
        await b.Joins.JoinAsync(code, false, CancellationToken.None);

        var outcome = await c.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.Equal(403, outcome.Status);
        Assert.Null(a.Book.Find(c.ServerId));
    }

    /// <summary>
    /// An expired code is refused on both sides.
    /// True: codes stop working after their day.
    /// False: a code would work forever.
    /// </summary>
    [Fact]
    public async Task Join_ExpiredCode_Refused()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var code = a.Joins.MakeCode(null, true).Encode();
        _network.Clock.Advance(TimeSpan.FromDays(2));

        var outcome = await b.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.Equal(403, outcome.Status);
        Assert.Null(a.Book.Find(b.ServerId));
    }

    /// <summary>
    /// A code that waits for the admin connects only after the admin accepts and the joiner asks again.
    /// True: an admin can review each join.
    /// False: a reviewed code would connect without consent.
    /// </summary>
    [Fact]
    public async Task Join_AdminReview_WaitsThenConnects()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var code = a.Joins.MakeCode(null, acceptOnUse: false).Encode();

        var first = await b.Joins.JoinAsync(code, false, CancellationToken.None);
        var pending = a.Store.Load().Pending.Single();
        a.Book.Accept(new Jellyfin.Plugin.Zooid.Services.Connections.PublicIdentity(pending.ServerId, pending.SigningPublicKey, pending.ExchangePublicKey, pending.InstallMarker), pending.Name, pending.Role, pending.Urls, pending.AllowPrivateNetwork);
        var second = await b.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.Equal(202, first.Status);
        Assert.Equal(200, second.Status);
        Assert.True(b.Book.Find(a.ServerId)?.Identity?.Accepted);
    }

    /// <summary>
    /// A join that waits on the other admin finishes on its own once that admin accepts, and the code never leaves the server.
    /// True: the joiner's admin does not have to come back and press Join again.
    /// False: an accepted join would stay unfinished until someone retried it by hand.
    /// </summary>
    [Fact]
    public async Task RetryOutgoing_AfterTheAdminAccepts_Connects()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var code = a.Joins.MakeCode(null, acceptOnUse: false).Encode();
        await b.Joins.JoinAsync(code, false, CancellationToken.None);
        var waiting = Assert.Single(b.Store.Load().Outgoing);
        Assert.Equal(a.ServerId, waiting.ServerId);

        var pending = a.Store.Load().Pending.Single();
        a.Book.Accept(new Jellyfin.Plugin.Zooid.Services.Connections.PublicIdentity(pending.ServerId, pending.SigningPublicKey, pending.ExchangePublicKey, pending.InstallMarker), pending.Name, pending.Role, pending.Urls, pending.AllowPrivateNetwork);
        await b.Joins.RetryOutgoingAsync(CancellationToken.None);

        Assert.True(b.Book.Find(a.ServerId)?.Identity?.Accepted);
        Assert.Empty(b.Store.Load().Outgoing);
    }

    /// <summary>
    /// A join to a server that cannot be reached is kept to try again, and a code that ran out is dropped.
    /// True: a server that is down for a while is joined once it is back, and old codes do not pile up.
    /// False: a join would be lost to a short outage, or tried forever.
    /// </summary>
    [Fact]
    public async Task Join_Unreachable_KeptUntilTheCodeRunsOut()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var made = Jellyfin.Plugin.Zooid.Services.Connections.JoinCode.Decode(a.Joins.MakeCode(null, acceptOnUse: true).Encode())!;
        var away = (made with { Url = "https://away.test" }).Encode();

        var outcome = await b.Joins.JoinAsync(away, false, CancellationToken.None);
        Assert.Equal(503, outcome.Status);
        Assert.Single(b.Store.Load().Outgoing);

        _network.Clock.Advance(System.TimeSpan.FromDays(2));
        await b.Joins.RetryOutgoingAsync(CancellationToken.None);

        Assert.Empty(b.Store.Load().Outgoing);
    }

    /// <summary>
    /// Withdrawing a started join stops it.
    /// True: the admin can give up on a join that will never be accepted.
    /// False: a join would be tried until its code ran out whatever the admin wanted.
    /// </summary>
    [Fact]
    public async Task WithdrawOutgoing_StopsTheJoin()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: false).Encode(), false, CancellationToken.None);

        Assert.True(b.Joins.WithdrawOutgoing(a.ServerId));
        Assert.False(b.Joins.WithdrawOutgoing(a.ServerId));
        Assert.Empty(b.Store.Load().Outgoing);
    }

    /// <summary>
    /// A blocked server cannot join.
    /// True: Block server keeps a server out.
    /// False: a blocked server could rejoin with a new code.
    /// </summary>
    [Fact]
    public async Task Join_Blocked_Refused()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        a.Config.Configuration.BlockedServerIds.Add(b.ServerId);
        var code = a.Joins.MakeCode(null, true).Encode();

        var outcome = await b.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.Equal(403, outcome.Status);
    }

    /// <summary>
    /// A server cannot join itself.
    /// True: pasting your own code gives a clear message.
    /// False: a server would list itself as a connection.
    /// </summary>
    [Fact]
    public async Task Join_OwnCode_Refused()
    {
        var a = _network.Add("a");
        var code = a.Joins.MakeCode(null, true).Encode();

        var outcome = await a.Joins.JoinAsync(code, false, CancellationToken.None);

        Assert.Equal(403, outcome.Status);
        Assert.Empty(a.Config.Configuration.Servers);
    }

    /// <summary>
    /// After joining, each side's signed calls pass the other's checks.
    /// True: the pair key both sides worked out is the same.
    /// False: connected servers could not talk.
    /// </summary>
    [Fact]
    public async Task Join_ThenSignedCall_Passes()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, true).Encode(), false, CancellationToken.None);

        using var response = await b.Peers.SendAsync(b.Book.Find(a.ServerId)!, System.Net.Http.HttpMethod.Post, "/Zooid/Test", new { x = 1 }, CancellationToken.None);

        Assert.True(response.IsSuccessStatusCode);
    }

    /// <summary>
    /// An answer changed after it was signed is refused before anyone reads it.
    /// True: someone in the middle cannot forge a catalog or a ticket.
    /// False: a changed answer would be trusted.
    /// </summary>
    [Fact]
    public async Task SignedCall_TamperedAnswer_Throws()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, true).Encode(), false, CancellationToken.None);
        _network.TamperAnswers = true;

        await Assert.ThrowsAnyAsync<System.Net.Http.HttpRequestException>(() => b.Peers.SendAsync(b.Book.Find(a.ServerId)!, System.Net.Http.HttpMethod.Post, "/Zooid/Test", new { x = 1 }, CancellationToken.None));
    }
}
