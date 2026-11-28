using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The join transport must read the answer a real Jellyfin server sends.
/// </summary>
public sealed class HttpJoinTransportTests
{
    /// <summary>
    /// An answer that names its role in words, as Jellyfin writes enums, is read.
    /// True: a join to a real server finishes on both sides.
    /// False: the host connects and the joiner reports a refusal, leaving the two servers half joined.
    /// </summary>
    [Fact]
    public async Task SendAsync_RoleAsName_ReadsAnswer()
    {
        const string json = "{\"ServerId\":\"host\",\"Name\":\"source-a\",\"Role\":\"Depot\",\"Urls\":[\"http://127.0.0.1:8096\"],\"Proof\":\"p\"}";
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        var transport = new HttpJoinTransport(new ControllerHttpClientFactory(handler), NullLogger<HttpJoinTransport>.Instance);

        var (status, answer) = await transport.SendAsync("http://127.0.0.1:8096", allowPrivateNetwork: true, new JoinRequest(), CancellationToken.None);

        Assert.Equal(200, status);
        Assert.NotNull(answer);
        Assert.Equal(ServerRole.Depot, answer!.Role);
        Assert.Equal("source-a", answer.Name);
    }
}
