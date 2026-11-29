using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A disconnect must end the connection on both servers when it can, and on this one always.
/// </summary>
public sealed class DisconnectServiceTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// A disconnect reaches the other server, which drops this one too.
    /// True: both servers stop listing each other.
    /// False: the other server would keep a connection this one ended.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_Reachable_EndsItOnBothServers()
    {
        var (a, b) = await ConnectedAsync();

        var done = await a.Disconnects.DisconnectAsync(b.ServerId);

        Assert.True(done);
        Assert.Null(a.EntryFor(b));
        Assert.Null(b.EntryFor(a));
    }

    /// <summary>
    /// A server that already dropped this one refuses the call, and the disconnect still ends it here.
    /// True: a connection the other side ended first can still be disconnected.
    /// False: a refusal would leave a dead connection here.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_PeerRefuses_StillDisconnectsHere()
    {
        var (a, b) = await ConnectedAsync();
        b.Book.Disconnect(a.ServerId);

        var done = await a.Disconnects.DisconnectAsync(b.ServerId);

        Assert.True(done);
        Assert.Null(a.EntryFor(b));
    }

    /// <summary>
    /// A call to the other server that runs out of time still ends the connection here.
    /// True: a peer that never answers cannot keep a connection the admin ended.
    /// False: the cancelled call would escape before the connection is dropped.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_TellCancelled_StillDisconnectsHere()
    {
        var (a, b) = await ConnectedAsync();
        _network.Delivering = _ => throw new OperationCanceledException();

        var done = await a.Disconnects.DisconnectAsync(b.ServerId);

        Assert.True(done);
        Assert.Null(a.EntryFor(b));
        Assert.NotNull(b.EntryFor(a));
    }

    /// <summary>
    /// When the other server ends the connection while this one is telling it, the disconnect still reports success.
    /// True: two admins who disconnect at once both see the connection end.
    /// False: the later side would show "no such connection" for a disconnect that happened.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_PeerEndsItAtTheSameMoment_ReturnsTrue()
    {
        var (a, b) = await ConnectedAsync();
        _network.Delivering = node =>
        {
            if (node == b)
            {
                a.Disconnects.Disconnected(b.ServerId);
            }
        };

        var done = await a.Disconnects.DisconnectAsync(b.ServerId);

        Assert.True(done);
        Assert.Null(a.EntryFor(b));
        Assert.Null(b.EntryFor(a));
    }

    /// <summary>
    /// A server that turned this one off still takes its disconnect.
    /// True: the other server drops a connection this one ended, even while it had it turned off.
    /// False: the other server would keep a dead connection it never learns about.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_PeerTurnedThisOneOff_EndsItOnBothServers()
    {
        var (a, b) = await ConnectedAsync();
        b.EntryFor(a)!.IsEnabled = false;

        var done = await a.Disconnects.DisconnectAsync(b.ServerId);

        Assert.True(done);
        Assert.Null(a.EntryFor(b));
        Assert.Null(b.EntryFor(a));
    }

    /// <summary>
    /// A server whose address lock leaves this one out still takes its disconnect.
    /// True: a connection that moved address can still end itself on both servers.
    /// False: the other server would keep a connection this one ended.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_OutsidePeerAddressLock_EndsItOnBothServers()
    {
        var (a, b) = await ConnectedAsync();
        b.EntryFor(a)!.AddressLock.Add("203.0.113.0/24");

        var done = await a.Disconnects.DisconnectAsync(b.ServerId);

        Assert.True(done);
        Assert.Null(b.EntryFor(a));
    }

    /// <summary>
    /// A server that is not a connection is not disconnected.
    /// True: the caller learns there was nothing to end.
    /// False: a stale request would read as a disconnect.
    /// </summary>
    [Fact]
    public async Task DisconnectAsync_NotAConnection_ReturnsFalse()
    {
        var (a, _) = await ConnectedAsync();

        var done = await a.Disconnects.DisconnectAsync(new string('z', 32));

        Assert.False(done);
    }

    /// <summary>
    /// A disconnect the other server sent ends it here without calling that server back.
    /// True: the two servers never bounce disconnects between them.
    /// False: each disconnect would call the other side again.
    /// </summary>
    [Fact]
    public async Task Disconnected_FromPeer_DoesNotCallBack()
    {
        var (a, b) = await ConnectedAsync();

        var done = b.Disconnects.Disconnected(a.ServerId);

        Assert.True(done);
        Assert.Null(b.EntryFor(a));
        Assert.NotNull(a.EntryFor(b));
    }

    /// <summary>
    /// A disconnect from a server that is not a connection changes nothing.
    /// True: only a real connection can be ended.
    /// False: a stranger's ID would read as a disconnect.
    /// </summary>
    [Fact]
    public async Task Disconnected_NotAConnection_ReturnsFalse()
    {
        var (_, b) = await ConnectedAsync();

        var done = b.Disconnects.Disconnected(new string('z', 32));

        Assert.False(done);
    }

    private async Task<(ConnectNode A, ConnectNode B)> ConnectedAsync()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: true).Encode(), false, CancellationToken.None);
        return (a, b);
    }
}
