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

    /// <summary>
    /// The route that ends a connection lets a caller through that is turned off here.
    /// True: a server learns that a connection it turned off was ended on the other side.
    /// False: the turned off connection would stay here after the other server dropped it.
    /// </summary>
    [Fact]
    public async Task EndsConnectionRoute_TurnedOffCaller_Passes()
    {
        var (host, caller) = await ConnectedAsync();
        host.Book.Find(caller.ServerId)!.IsEnabled = false;

        var (ran, _) = await RunAsync(host, caller, new ZooidEndsConnectionAttribute());

        Assert.True(ran);
    }

    /// <summary>
    /// The route that ends a connection lets a caller through from outside its address lock.
    /// True: a connection that moved address can still end itself here.
    /// False: the connection would stay here after the other server dropped it.
    /// </summary>
    [Fact]
    public async Task EndsConnectionRoute_OutsideAddressLock_Passes()
    {
        var (host, caller) = await ConnectedAsync();
        host.Book.Find(caller.ServerId)!.AddressLock.Add("203.0.113.0/24");

        var (ran, _) = await RunAsync(host, caller, new ZooidEndsConnectionAttribute());

        Assert.True(ran);
    }

    /// <summary>
    /// Any other route still refuses a caller that is turned off or outside its address lock.
    /// True: turning a connection off or locking its address still stops its calls.
    /// False: a turned off or locked out server could read from this one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OtherRoute_TurnedOffOrLockedOut_Refused(bool locked)
    {
        var (host, caller) = await ConnectedAsync();
        var entry = host.Book.Find(caller.ServerId)!;
        if (locked)
        {
            entry.AddressLock.Add("203.0.113.0/24");
        }
        else
        {
            entry.IsEnabled = false;
        }

        var (ran, status) = await RunAsync(host, caller);

        Assert.False(ran);
        Assert.Equal(403, status);
    }

    /// <summary>
    /// A call the address lock refuses is remembered with its address, once its signature proves the sender.
    /// True: the Connections page shows the address to lock to.
    /// False: an admin locked out by a wrong entry could not tell where the calls come from.
    /// </summary>
    [Fact]
    public async Task OtherRoute_LockedOut_RecordsAddress()
    {
        var (host, caller) = await ConnectedAsync();
        host.Book.Find(caller.ServerId)!.AddressLock.Add("203.0.113.0/24");

        await RunAsync(host, caller);

        var last = host.Lock.LastCallerOf(caller.ServerId);
        Assert.NotNull(last);
        Assert.Equal("127.0.0.1", last!.Address);
        Assert.True(last.Refused);
    }

    /// <summary>
    /// A lock to a host name passes a call from an address that name resolves to.
    /// True: a connection can be locked to the other server's DNS name.
    /// False: a host name in the lock would refuse every call, as kelp.family did.
    /// </summary>
    [Fact]
    public async Task OtherRoute_LockedToHostName_Passes()
    {
        var (host, caller) = await ConnectedAsync();
        host.Book.Find(caller.ServerId)!.AddressLock.Add("localhost");

        var (ran, _) = await RunAsync(host, caller);

        Assert.True(ran);
        Assert.False(host.Lock.LastCallerOf(caller.ServerId)!.Refused);
    }

    /// <summary>
    /// The route that ends a connection still refuses a blocked or unknown caller.
    /// True: only a server that is a connection here can end one.
    /// False: a blocked server or a stranger could reach the route.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndsConnectionRoute_BlockedOrUnknown_Refused(bool blocked)
    {
        var (host, caller) = await ConnectedAsync();
        if (blocked)
        {
            host.Config.Configuration.BlockedServerIds.Add(caller.ServerId);
        }
        else
        {
            host.Book.Disconnect(caller.ServerId);
        }

        var (ran, status) = await RunAsync(host, caller, new ZooidEndsConnectionAttribute());

        Assert.False(ran);
        Assert.Equal(403, status);
    }

    /// <summary>
    /// The route that ends a connection still refuses a bad signature and a replay.
    /// True: no one can end a connection with a forged or repeated call.
    /// False: a captured disconnect could be sent again, or a forged one accepted.
    /// </summary>
    [Fact]
    public async Task EndsConnectionRoute_BadSignatureOrReplay_Refused()
    {
        var (host, caller) = await ConnectedAsync();
        host.Book.Find(caller.ServerId)!.IsEnabled = false;
        var (http, _) = SignedContext(host, caller);
        var forged = Copy(http);
        forged.Request.Headers[RequestSignature.SignatureHeader] = "AAAA";
        var marker = new ZooidEndsConnectionAttribute();

        var forgedRan = await RanAsync(host, forged, marker);
        var firstRan = await RanAsync(host, http, marker);
        var replayRan = await RanAsync(host, Copy(http), marker);

        Assert.False(forgedRan);
        Assert.True(firstRan);
        Assert.False(replayRan);
    }

    private async Task<(bool Ran, int? Status)> RunAsync(ConnectNode host, ConnectNode caller, params object[] metadata)
    {
        var (http, _) = SignedContext(host, caller);
        var executing = Executing(http, metadata);
        var ran = false;

        await Filter(host).OnResourceExecutionAsync(executing, () =>
        {
            ran = true;
            return Write(http, 204, string.Empty);
        });

        return (ran, (executing.Result as StatusCodeResult)?.StatusCode);
    }

    private static async Task<bool> RanAsync(ConnectNode host, HttpContext http, params object[] metadata)
    {
        var ran = false;
        await Filter(host).OnResourceExecutionAsync(Executing(http, metadata), () =>
        {
            ran = true;
            return Write(http, 204, string.Empty);
        });

        return ran;
    }

    private static DefaultHttpContext Copy(HttpContext source)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = source.Request.Method;
        http.Request.Path = source.Request.Path;
        http.Connection.RemoteIpAddress = source.Connection.RemoteIpAddress;
        foreach (var header in source.Request.Headers)
        {
            http.Request.Headers[header.Key] = header.Value;
        }

        http.Response.Body = new MemoryStream();
        return http;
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

    /// <summary>
    /// A body with no stated length is refused once it passes the limit, without reading the rest.
    /// True: a stranger cannot make this server hold or store an endless body.
    /// False: one unsigned request could fill the memory or the disk.
    /// </summary>
    [Fact]
    public async Task EndlessBody_StopsAtTheLimit()
    {
        var (host, _) = await ConnectedAsync();
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Path = "/Zooid/Peer/Hints";
        using var endless = new ClientEndlessStream(long.MaxValue);
        http.Request.Body = endless;
        var executing = Executing(http);

        await Filter(host).OnResourceExecutionAsync(executing, () => throw new InvalidOperationException("The route ran"));

        Assert.Equal(413, Assert.IsType<StatusCodeResult>(executing.Result).StatusCode);
        Assert.InRange(endless.BytesRead, ZooidSignedFilter.MaxBodyBytes, ZooidSignedFilter.MaxBodyBytes + (1024 * 1024));
    }

    /// <summary>
    /// The route reads the same body the signature was checked against.
    /// True: a peer route gets the whole request.
    /// False: the route would find an empty body, since the check already read it.
    /// </summary>
    [Fact]
    public async Task SignedRequest_RouteReadsTheBody()
    {
        var (host, caller) = await ConnectedAsync();
        var (http, _) = SignedContext(host, caller);
        var seen = -1L;

        await Filter(host).OnResourceExecutionAsync(Executing(http), async () =>
        {
            using var copy = new MemoryStream();
            await http.Request.Body.CopyToAsync(copy);
            seen = copy.Length;
            return await Write(http, 200, "{}");
        });

        Assert.Equal(http.Request.Body.Length, seen);
    }
}
