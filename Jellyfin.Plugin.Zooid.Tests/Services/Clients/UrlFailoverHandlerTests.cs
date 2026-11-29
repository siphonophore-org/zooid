using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The failover handler tries a server's addresses in turn, through the chain each address's private setting calls for, and never sends a write twice.
/// </summary>
public sealed class UrlFailoverHandlerTests
{
    private readonly List<string> _asked = new();

    /// <summary>
    /// A read that times out on Server URL moves on to the alternative URL, through the public chain when that address must be public.
    /// True: a slow main address does not stop reads, and the backup keeps its own private rule.
    /// False: reads would fail while the main address hangs, or a public only backup would skip the guard.
    /// </summary>
    [Fact]
    public async Task Send_ReadTimesOut_MovesOn()
    {
        using var invoker = Invoker(_ => throw new TaskCanceledException("slow"));

        using var answer = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://main.test/Zooid/Peer/Capabilities"), CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(new[] { "private:main.test", "public:backup.test" }, _asked.ToArray());
    }

    /// <summary>
    /// A write that times out after it may have reached the server is not sent to another address.
    /// True: a hint or a play report is never applied twice.
    /// False: a slow answer would make a write land on the server twice.
    /// </summary>
    [Fact]
    public async Task Send_WriteTimesOut_DoesNotMoveOn()
    {
        using var invoker = Invoker(_ => throw new TaskCanceledException("slow"));

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => invoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://main.test/Zooid/Peer/Queue"), CancellationToken.None));
        Assert.Equal(new[] { "private:main.test" }, _asked.ToArray());
    }

    private HttpMessageInvoker Invoker(Func<HttpRequestMessage, HttpResponseMessage> onMain)
    {
        var server = new SourceServer { Key = "k", Url = "https://main.test", AllowPrivateNetwork = true };
        server.AlternativeUrls.Add(new AlternativeUrl { Url = "https://backup.test", AllowPrivateNetwork = false });
        HttpResponseMessage Answer(string chain, HttpRequestMessage request)
        {
            _asked.Add(chain + ":" + request.RequestUri!.Host);
            return request.RequestUri.Host == "main.test" ? onMain(request) : new HttpResponseMessage(HttpStatusCode.OK);
        }

        var handler = new UrlFailoverHandler(server, new UrlChooser(new ManualTimeProvider()), new StubHandler(r => Answer("private", r)), new StubHandler(r => Answer("public", r)));
        return new HttpMessageInvoker(handler);
    }
}
