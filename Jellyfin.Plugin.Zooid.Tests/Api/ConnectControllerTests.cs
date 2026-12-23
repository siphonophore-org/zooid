using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The routes other servers call to connect answer only the caller the signature names, and a disconnect ends only that caller's connection.
/// </summary>
public sealed class ConnectControllerTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// A disconnect signed by a connection drops it here and forgets its rows.
    /// True: the other server ending the connection ends it on this server too.
    /// False: this server would keep a connection the other one already ended.
    /// </summary>
    [Fact]
    public async Task Disconnect_SignedConnection_DisconnectsAndForgetsRows()
    {
        var (a, b) = await ConnectedAsync();
        var row = b.Harness.AddContent("item", serverKey: b.EntryFor(a)!.Key);

        var result = Controller(b, a.ServerId).Disconnect();

        Assert.IsType<NoContentResult>(result);
        Assert.Null(b.EntryFor(a));
        Assert.Null(b.Harness.Content.GetBySourceItemId(row.SourceItemId));
    }

    /// <summary>
    /// A disconnect from a caller that is not a connection answers 404 and leaves the connections alone.
    /// True: only the caller the signature names can end its own connection.
    /// False: a caller could end a connection it is not part of.
    /// </summary>
    [Fact]
    public async Task Disconnect_UnknownCaller_NotFound()
    {
        var (a, b) = await ConnectedAsync();

        var result = Controller(b, new string('z', 32)).Disconnect();

        Assert.IsType<NotFoundResult>(result);
        Assert.NotNull(b.EntryFor(a));
    }

    /// <summary>
    /// An unsigned disconnect is refused before the route runs.
    /// True: no one but a connection can end a connection.
    /// False: anyone could cut this server off from its connections.
    /// </summary>
    [Fact]
    public async Task Disconnect_Unsigned_Refused()
    {
        var (a, b) = await ConnectedAsync();
        using var client = _network.UnsignedClient();

        using var response = await client.PostAsync(new Uri(b.Url + DisconnectService.DisconnectPath), null, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotNull(b.EntryFor(a));
    }

    /// <summary>
    /// A server that joins may be called back at private addresses only when it called from one.
    /// True: a server on the home network or an overlay network connects by its private address.
    /// False: a server on the internet could point this one at an address inside its network.
    /// </summary>
    /// <param name="address">The address the join came from.</param>
    /// <param name="expected">Whether the connection may use private addresses.</param>
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("::ffff:192.168.1.5", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("1.1.1.1", false)]
    [InlineData("2606:4700::1", false)]
    public void Join_CallerAddress_DecidesPrivateNetwork(string address, bool expected)
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var controller = Controller(a, b.ServerId);
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse(address);

        var answer = controller.Join(JoinRequestFrom(a, b));

        Assert.IsType<OkObjectResult>(answer.Result);
        Assert.Equal(expected, a.EntryFor(b)!.AllowPrivateNetwork);
    }

    /// <summary>
    /// Builds the request a joiner sends with a code the host just made, which connects on use.
    /// </summary>
    private static JoinRequest JoinRequestFrom(ConnectNode host, ConnectNode joiner)
    {
        var code = JoinCode.Decode(host.Joins.MakeCode(null, acceptOnUse: true).Encode())!;
        var me = PublicIdentity.Of(joiner.Identity.Get());
        return new JoinRequest
        {
            CodeId = JoinService.CodeIdOf(code.Secret),
            ServerId = me.ServerId,
            SigningPublicKey = me.SigningPublicKey,
            ExchangePublicKey = me.ExchangePublicKey,
            InstallMarker = me.InstallMarker,
            Name = "b",
            Urls = { "https://b.test" },
            Proof = JoinProof.Joiner(code.SecretBytes(), code.ServerId, me)
        };
    }

    private async Task<(ConnectNode A, ConnectNode B)> ConnectedAsync()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        await b.Joins.JoinAsync(a.Joins.MakeCode(null, acceptOnUse: true).Encode(), false, CancellationToken.None);
        return (a, b);
    }

    /// <summary>
    /// Builds the controller over one simulated server, as called by the server the signature names.
    /// </summary>
    private ConnectController Controller(ConnectNode node, string signedBy)
        => node.Harness.Signed(
            new ConnectController(node.Joins, node.Introductions, new JoinRateLimiter(_network.Clock), node.Disconnects, NullLogger<ConnectController>.Instance),
            signedBy);
}
