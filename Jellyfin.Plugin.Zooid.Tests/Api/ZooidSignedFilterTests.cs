using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The signed filter must let only signed requests through and sign every answer it lets out, and only with the status the caller gets.
/// </summary>
public sealed class ZooidSignedFilterTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// A signed request runs the route, and its answer carries a signature the caller accepts.
    /// True: connected servers can talk.
    /// False: every signed call would be refused or fail its answer check.
    /// </summary>
    [Fact]
    public async Task SignedRequest_AnswerVerifies()
    {
        var (host, caller) = await ConnectedAsync();
        var (http, nonce) = SignedContext(host, caller);
        var ran = false;

        await Filter(host).OnResourceExecutionAsync(Executing(http), () =>
        {
            ran = true;
            return Write(http, 200, "{\"ok\":true}");
        });

        Assert.True(ran);
        Assert.True(caller.Signer.VerifyAnswer(ToResponse(http), caller.Directory.Find(host.ServerId)!, nonce, Body(http)));
    }

    /// <summary>
    /// An unsigned request is refused with 403 and the route never runs.
    /// True: strangers cannot reach peer routes.
    /// False: anyone could call a peer route.
    /// </summary>
    [Fact]
    public async Task UnsignedRequest_Refused()
    {
        var (host, _) = await ConnectedAsync();
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.Path = "/Zooid/Content/Pieces/x";
        var executing = Executing(http);
        var ran = false;

        await Filter(host).OnResourceExecutionAsync(executing, () =>
        {
            ran = true;
            return Write(http, 200, "{}");
        });

        Assert.False(ran);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(executing.Result).StatusCode);
    }

    /// <summary>
    /// A route that throws leaves its answer unsigned, so the error written after the filter is not under a signature for another status.
    /// True: the caller sees the server's error, not a signature mismatch.
    /// False: every route error would read as a forged answer.
    /// </summary>
    [Fact]
    public async Task RouteThrows_AnswerUnsigned()
    {
        var (host, caller) = await ConnectedAsync();
        var (http, _) = SignedContext(host, caller);

        await Filter(host).OnResourceExecutionAsync(Executing(http), () =>
            Task.FromResult(new ResourceExecutedContext(Action(http), new List<IFilterMetadata>()) { Exception = new InvalidOperationException("boom") }));

        Assert.False(http.Response.Headers.ContainsKey(RequestSignature.SignatureHeader));
    }

    /// <summary>
    /// A stream route is let through unsigned, and its body is not held in memory.
    /// True: files stream straight to the caller and are checked piece by piece.
    /// False: a whole film would be held in memory to sign it.
    /// </summary>
    [Fact]
    public async Task StreamRoute_NotHeldOrSigned()
    {
        var (host, caller) = await ConnectedAsync();
        var (http, _) = SignedContext(host, caller);
        var original = http.Response.Body;
        Stream? seen = null;

        await Filter(host).OnResourceExecutionAsync(Executing(http, new ZooidStreamAttribute()), () =>
        {
            seen = http.Response.Body;
            return Write(http, 200, "bytes");
        });

        Assert.Same(original, seen);
        Assert.False(http.Response.Headers.ContainsKey(RequestSignature.SignatureHeader));
    }

    /// <summary>
    /// A route that ends the caller's connection still answers under a signature the caller accepts.
    /// True: a server that takes a disconnect answers it, and the caller reads that answer.
    /// False: every disconnect the other server takes would read as an unsigned answer.
    /// </summary>
    [Fact]
    public async Task RouteEndsTheConnection_AnswerStillVerifies()
    {
        var (host, caller) = await ConnectedAsync();
        var (http, nonce) = SignedContext(host, caller);
        var known = caller.Directory.Find(host.ServerId)!;

        await Filter(host).OnResourceExecutionAsync(Executing(http), () =>
        {
            host.Book.Disconnect(caller.ServerId);
            return Write(http, 204, string.Empty);
        });

        Assert.Null(host.Book.Find(caller.ServerId));
        Assert.True(caller.Signer.VerifyAnswer(ToResponse(http), known, nonce, Body(http)));
    }

    private async Task<(ConnectNode Host, ConnectNode Caller)> ConnectedAsync()
    {
        var host = _network.Add("host");
        var caller = _network.Add("caller");
        await caller.Joins.JoinAsync(host.Joins.MakeCode(null, acceptOnUse: true).Encode(), false, CancellationToken.None);
        return (host, caller);
    }

    private static ZooidSignedFilter Filter(ConnectNode node) =>
        new(node.Verifier, node.Identity, node.Keys, node.Directory, TimeProvider.System, NullLogger<ZooidSignedFilter>.Instance);

    private (DefaultHttpContext Http, string Nonce) SignedContext(ConnectNode host, ConnectNode caller)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, host.Url + "/Zooid/Content/Pieces/x");
        var nonce = caller.Signer.Sign(request, caller.Directory.Find(host.ServerId)!, Array.Empty<byte>());
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.Path = "/Zooid/Content/Pieces/x";
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        foreach (var header in request.Headers)
        {
            http.Request.Headers[header.Key] = header.Value.First();
        }

        http.Response.Body = new MemoryStream();
        return (http, nonce);
    }

    private static ActionContext Action(HttpContext http, params object[] metadata) =>
        new(http, new RouteData(), new ActionDescriptor { EndpointMetadata = metadata.ToList() });

    private static ResourceExecutingContext Executing(HttpContext http, params object[] metadata) =>
        new(Action(http, metadata), new List<IFilterMetadata>(), new List<Microsoft.AspNetCore.Mvc.ModelBinding.IValueProviderFactory>());

    private static async Task<ResourceExecutedContext> Write(HttpContext http, int status, string body)
    {
        http.Response.StatusCode = status;
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(body));
        return new ResourceExecutedContext(Action(http), new List<IFilterMetadata>());
    }

    private static byte[] Body(HttpContext http) => ((MemoryStream)http.Response.Body).ToArray();

    private static HttpResponseMessage ToResponse(HttpContext http)
    {
        var response = new HttpResponseMessage((HttpStatusCode)http.Response.StatusCode);
        foreach (var header in http.Response.Headers)
        {
            response.Headers.TryAddWithoutValidation(header.Key, header.Value.ToString());
        }

        return response;
    }
}
