using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// An introduction must connect two servers only when both agree, with the introducer only carrying the ticket.
/// </summary>
public sealed class IntroductionServiceTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    private async Task<(ConnectNode A, ConnectNode B, ConnectNode C)> TriangleAsync()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var c = _network.Add("c");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, true).Encode(), false, CancellationToken.None);
        await c.Joins.JoinAsync(a.Joins.MakeCode(null, true).Encode(), false, CancellationToken.None);
        return (a, b, c);
    }

    /// <summary>
    /// With both admins agreeing, B and C end up connected.
    /// True: a friend can be introduced through a shared server.
    /// False: introductions would never connect anyone.
    /// </summary>
    [Fact]
    public async Task Introduce_BothAgree_Connects()
    {
        var (a, b, c) = await TriangleAsync();

        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);
        await b.Introductions.AgreeAsync(c.ServerId, a.ServerId, CancellationToken.None);
        var connected = await c.Introductions.AcceptIntroductionAsync(b.ServerId, CancellationToken.None);

        Assert.True(connected);
        Assert.True(b.Book.Find(c.ServerId)?.Identity?.Accepted);
        Assert.True(c.Book.Find(b.ServerId)?.Identity?.Accepted);
    }

    /// <summary>
    /// Until B agrees, nothing reaches C.
    /// True: the introduced server always has a say.
    /// False: A could connect B to anyone.
    /// </summary>
    [Fact]
    public async Task Introduce_BeforeBAgrees_NothingAtC()
    {
        var (a, b, c) = await TriangleAsync();

        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);

        Assert.Contains(b.Store.Load().Pending, p => p.Kind == PendingKind.IntroduceAsk);
        Assert.DoesNotContain(c.Store.Load().Pending, p => p.Kind == PendingKind.Introduction);
    }

    /// <summary>
    /// When A manages B, B agrees at once, and C still decides.
    /// True: a manager answers for the server it manages, not for others.
    /// False: a manager could not help, or could connect C without C's yes.
    /// </summary>
    [Fact]
    public async Task Introduce_ManagerOfB_SkipsBButNotC()
    {
        var (a, b, c) = await TriangleAsync();
        b.Config.Configuration.ManagerServerId = a.ServerId;

        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);

        Assert.Contains(c.Store.Load().Pending, p => p.Kind == PendingKind.Introduction && p.ServerId == b.ServerId);
        Assert.Null(c.Book.Find(b.ServerId));
    }

    /// <summary>
    /// A ticket cannot be used twice.
    /// True: a captured ticket cannot connect again after a cut.
    /// False: an old ticket would reconnect a cut server.
    /// </summary>
    [Fact]
    public async Task TicketJoin_Reused_Refused()
    {
        var (a, b, c) = await TriangleAsync();
        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);
        await b.Introductions.AgreeAsync(c.ServerId, a.ServerId, CancellationToken.None);
        var pending = c.Store.Load().Pending.Single(p => p.Kind == PendingKind.Introduction);
        await c.Introductions.AcceptIntroductionAsync(b.ServerId, CancellationToken.None);
        b.Book.Disconnect(c.ServerId);
        c.Store.Update(s => s.Pending.Add(pending));

        var again = await c.Introductions.AcceptIntroductionAsync(b.ServerId, CancellationToken.None);

        Assert.False(again);
        Assert.Null(b.Book.Find(c.ServerId));
    }

    /// <summary>
    /// A used ticket's nonce is kept only until the ticket runs out.
    /// True: the list of used tickets stays small however many introductions are made.
    /// False: every nonce would be kept forever.
    /// </summary>
    [Fact]
    public async Task TicketJoin_UsedTicketRunsOut_NonceForgotten()
    {
        var (a, b, c) = await TriangleAsync();
        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);
        await b.Introductions.AgreeAsync(c.ServerId, a.ServerId, CancellationToken.None);
        await c.Introductions.AcceptIntroductionAsync(b.ServerId, CancellationToken.None);
        Assert.Single(b.Store.Load().UsedTickets);

        _network.Clock.Advance(System.TimeSpan.FromDays(30));
        b.Book.Disconnect(c.ServerId);
        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);
        await b.Introductions.AgreeAsync(c.ServerId, a.ServerId, CancellationToken.None);
        await c.Introductions.AcceptIntroductionAsync(b.ServerId, CancellationToken.None);

        Assert.Single(b.Store.Load().UsedTickets);
        Assert.NotNull(b.Book.Find(c.ServerId));
    }

    /// <summary>
    /// When the server to introduce to is down, agreeing fails with a network error the route answers, and nothing reaches it.
    /// True: the admin who agreed hears the introduction did not go through and can agree again later.
    /// False: the introducer would answer as if the ticket was carried, and the ask would be dropped.
    /// </summary>
    [Fact]
    public async Task Agree_TargetDown_FailsAndKeepsTheAsk()
    {
        var (a, b, c) = await TriangleAsync();
        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);
        a.Book.Find(c.ServerId)!.Url = "https://away.test";

        await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() => b.Introductions.AgreeAsync(c.ServerId, a.ServerId, CancellationToken.None));

        Assert.Empty(c.Store.Load().Pending);
        Assert.Single(b.Store.Load().Pending);
    }

    /// <summary>
    /// A blocked introduced server is refused at C.
    /// True: Block server holds against introductions too.
    /// False: a blocked server could come back through a friend.
    /// </summary>
    [Fact]
    public async Task Introduce_BlockedAtC_Refused()
    {
        var (a, b, c) = await TriangleAsync();
        c.Config.Configuration.BlockedServerIds.Add(b.ServerId);
        b.Config.Configuration.ManagerServerId = a.ServerId;

        await a.Introductions.IntroduceAsync(b.ServerId, c.ServerId, CancellationToken.None);

        Assert.DoesNotContain(c.Store.Load().Pending, p => p.ServerId == b.ServerId);
    }
}
