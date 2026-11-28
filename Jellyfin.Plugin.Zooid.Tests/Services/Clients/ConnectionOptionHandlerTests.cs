using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The handler names the connection on every request that does not already name one, and sends nothing for a connection that is gone.
/// </summary>
public sealed class ConnectionOptionHandlerTests
{
    private static readonly ConnectionKeys Keys = new("peer", "sign", "exchange", "marker", 1, null, true, true, Array.Empty<string>());

    /// <summary>
    /// A request that names no connection is given this one.
    /// True: the signing handler further down signs it for this connection.
    /// False: the request would leave unsigned and be refused.
    /// </summary>
    [Fact]
    public async Task Send_NoConnectionNamed_NamesThisOne()
    {
        ConnectionKeys? seen = null;
        using var client = Client(() => Keys, request => seen = Named(request));

        using var response = await client.GetAsync(new Uri("https://peer.example/Zooid/Peer/Capabilities"));

        Assert.Same(Keys, seen);
    }

    /// <summary>
    /// A request that already names a connection keeps it.
    /// True: a caller that picked the connection itself is not overruled.
    /// False: the request would be signed for the wrong connection.
    /// </summary>
    [Fact]
    public async Task Send_ConnectionAlreadyNamed_KeepsIt()
    {
        var other = Keys with { ServerId = "other" };
        ConnectionKeys? seen = null;
        using var client = Client(() => Keys, request => seen = Named(request));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://peer.example/Zooid/Peer/Capabilities");
        request.Options.Set(ZooidSigningHandler.Connection, other);

        using var response = await client.SendAsync(request);

        Assert.Same(other, seen);
    }

    /// <summary>
    /// A connection that is gone sends nothing and fails the request.
    /// True: no unsigned request leaves for a server this one no longer connects to.
    /// False: the request would be sent unsigned.
    /// </summary>
    [Fact]
    public async Task Send_ConnectionGone_SendsNothing()
    {
        var sent = 0;
        using var client = Client(() => null, _ => sent++);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("https://peer.example/Zooid/Peer/Capabilities")));

        Assert.Equal(0, sent);
    }

    private static ConnectionKeys? Named(HttpRequestMessage request)
        => request.Options.TryGetValue(ZooidSigningHandler.Connection, out var keys) ? keys : null;

    private static HttpClient Client(Func<ConnectionKeys?> keys, Action<HttpRequestMessage> seen)
    {
        var inner = new StubHandler(request =>
        {
            seen(request);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        return new HttpClient(new ConnectionOptionHandler(keys) { InnerHandler = inner });
    }
}
