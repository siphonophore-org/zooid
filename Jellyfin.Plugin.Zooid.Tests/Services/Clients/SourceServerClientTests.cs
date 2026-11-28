using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The client must report who a connected server is through its signed peer routes, never leak a failure as success, and list the libraries it is offered.
/// </summary>
public sealed class SourceServerClientTests
{
    private const string PeerId = "0123456789abcdef0123456789abcdef";

    /// <summary>
    /// The constructor refuses a missing logger, HTTP client, or Server URL.
    /// True: a client is never built half wired.
    /// False: the first call would fail with a null reference far from its cause.
    /// </summary>
    [Fact]
    public void Constructor_MissingArgument_Throws()
    {
        using var http = new HttpClient(new ClientStubServer());

        Assert.Throws<ArgumentNullException>(() => new SourceServerClient(null!, http, ClientStubServer.Url, "v"));
        Assert.Throws<ArgumentNullException>(() => new SourceServerClient(NullLogger<SourceServerClient>.Instance, null!, ClientStubServer.Url, "v"));
        Assert.Throws<ArgumentNullException>(() => new SourceServerClient(NullLogger<SourceServerClient>.Instance, http, null!, "v"));
    }

    /// <summary>
    /// A Server URL saved with trailing slashes is called without them.
    /// True: every request path starts with exactly one slash.
    /// False: requests would go to "//Zooid", which a reverse proxy may refuse.
    /// </summary>
    [Fact]
    public void Constructor_TrailingSlashes_AreTrimmed()
    {
        using var client = new ClientStubServer().Client(ClientStubServer.Url + "//");

        Assert.Equal(ClientStubServer.Url, client.ServerUrl);
    }

    /// <summary>
    /// A server whose Zooid answers its capabilities tests as connected, with its ID, and nothing else is asked.
    /// True: the test reads only the signed capabilities route.
    /// False: the test would call Jellyfin's own API, which a connection cannot use.
    /// </summary>
    [Fact]
    public async Task TestConnectionAsync_ZooidAnswers_ReportsTheServer()
    {
        var server = new ClientStubServer().OnJson("/Zooid/Peer/Capabilities", "{\"ServerId\":\"" + PeerId + "\",\"PluginVersion\":\"1\"}");
        using var client = server.Client();

        var result = await client.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Equal(PeerId, result.ServerId);
        Assert.Equal("Connection successful", result.Message);
        Assert.Equal("/Zooid/Peer/Capabilities", Assert.Single(server.Seen).Path);
        Assert.Null(Assert.Single(server.Seen).Authorization);
    }

    /// <summary>
    /// A server without Zooid's routes tests as failed and says Zooid is not there.
    /// True: the operator learns the other server needs Zooid.
    /// False: a plain Jellyfin server would test as connected.
    /// </summary>
    [Fact]
    public async Task TestConnectionAsync_NoZooid_FailsAndSaysSo()
    {
        using var client = new ClientStubServer().Client();

        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("Zooid is not installed there", result.ErrorMessage);
    }

    /// <summary>
    /// A refusal or a server error tests as failed with the HTTP error.
    /// True: a refused connection shows why on the Servers page.
    /// False: a refused connection would test as connected.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TestConnectionAsync_Refused_Fails(HttpStatusCode status)
    {
        using var client = new ClientStubServer().OnStatus("/Zooid/Peer/Capabilities", status).Client();

        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.StartsWith("HTTP error: ", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// A connection that cannot be made tests as failed with the HTTP error.
    /// True: an unreachable server shows why on the Servers page.
    /// False: the page's request would fail with an unhandled error.
    /// </summary>
    [Fact]
    public async Task TestConnectionAsync_ConnectionFails_ReportsHttpError()
    {
        var server = new ClientStubServer().OnThrow("/Zooid/Peer/Capabilities", new HttpRequestException("no route to host"));
        using var client = server.Client();

        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Equal("HTTP error: no route to host", result.ErrorMessage);
    }

    /// <summary>
    /// A cancelled test throws and returns no result.
    /// True: closing the page stops the test without blaming the connection.
    /// False: a cancelled test would be reported as a failed connection.
    /// </summary>
    [Fact]
    public async Task TestConnectionAsync_Cancelled_Throws()
    {
        using var client = new ClientStubServer().Client();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TestConnectionAsync(cancelled.Token));
    }

    /// <summary>
    /// A disposed client tests as failed and sends nothing.
    /// True: a call after disposal is reported and never reaches the source.
    /// False: a disposed client would keep calling the source.
    /// </summary>
    [Fact]
    public async Task TestConnectionAsync_AfterDispose_FailsWithoutARequest()
    {
        var server = new ClientStubServer().OnJson("/Zooid/Peer/Capabilities", "{\"ServerId\":\"abc\"}");
        var client = server.Client();
        client.Dispose();
        client.Dispose();

        var result = await client.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Empty(server.Seen);
    }

    /// <summary>
    /// The libraries are read from the signed catalog route, in Jellyfin's own shape.
    /// True: the library picker lists what the server offers this one.
    /// False: the picker would be empty, or ask Jellyfin's administrator route.
    /// </summary>
    [Fact]
    public async Task GetLibrariesAsync_CatalogAnswers_ReturnsTheLibraries()
    {
        var server = new ClientStubServer().OnJson("/Zooid/Catalog/Libraries", "[{\"Name\":\"Movies\",\"ItemId\":\"lib-1\",\"Locations\":[\"/media/movies\"]}]");
        using var client = server.Client();

        var libraries = await client.GetLibrariesAsync();

        var library = Assert.Single(libraries);
        Assert.Equal(("Movies", "lib-1"), (library.Name, library.ItemId));
        Assert.Equal(new[] { "/media/movies" }, library.Locations);
        Assert.Equal(HttpMethod.Get, Assert.Single(server.Seen).Method);
    }

    /// <summary>
    /// A catalog that refuses or fails lists no libraries.
    /// True: the picker shows nothing to choose.
    /// False: a failing server would break the Servers page.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task GetLibrariesAsync_CatalogRefuses_ReturnsNone(HttpStatusCode status)
    {
        using var client = new ClientStubServer().OnStatus("/Zooid/Catalog/Libraries", status).Client();

        Assert.Empty(await client.GetLibrariesAsync());
    }

    /// <summary>
    /// A cancelled listing throws.
    /// True: a stopped request stops the listing.
    /// False: a cancellation would read as a server with no libraries.
    /// </summary>
    [Fact]
    public async Task GetLibrariesAsync_Cancelled_Throws()
    {
        using var client = new ClientStubServer().Client();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetLibrariesAsync(cancelled.Token));
    }
}
