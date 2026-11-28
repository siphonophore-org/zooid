using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The factory must build a client only for a connected entry at an address the SSRF guard passes, pick the guarded handler chain that fits the entry, and name the connection on every request so it is signed.
/// </summary>
public sealed class SourceServerClientFactoryTests
{
    private const string PeerId = "0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f";
    private readonly FakeConfigManager _config = new();
    private readonly List<string> _handlerNames = new();
    private readonly List<string> _sentThrough = new();
    private readonly List<string> _hostsAnswered = new();
    private string? _refuseHost;
    private readonly List<ConnectionKeys?> _named = new();
    private readonly SourceServerClientFactory _factory;

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceServerClientFactoryTests"/> class.
    /// </summary>
    public SourceServerClientFactoryTests()
    {
        _factory = new SourceServerClientFactory(Handlers(), NullLoggerFactory.Instance, _config, new UrlChooser(TimeProvider.System));
    }

    /// <summary>
    /// The constructor refuses each missing dependency.
    /// True: a broken registration fails when Jellyfin builds its services.
    /// False: it would fail on the first sync, far from the cause.
    /// </summary>
    [Fact]
    public void Constructor_MissingDependency_Throws()
    {
        var handlers = Handlers();

        Assert.Throws<ArgumentNullException>(() => new SourceServerClientFactory(null!, NullLoggerFactory.Instance, _config, new UrlChooser(TimeProvider.System)));
        Assert.Throws<ArgumentNullException>(() => new SourceServerClientFactory(handlers, null!, _config, new UrlChooser(TimeProvider.System)));
        Assert.Throws<ArgumentNullException>(() => new SourceServerClientFactory(handlers, NullLoggerFactory.Instance, null!, new UrlChooser(TimeProvider.System)));
        Assert.Throws<ArgumentNullException>(() => new SourceServerClientFactory(handlers, NullLoggerFactory.Instance, _config, null!));
        Assert.Throws<ArgumentNullException>(() => _factory.Create(null!));
    }

    /// <summary>
    /// An entry without an accepted connection builds no client and opens no handler.
    /// True: nothing is ever sent to a server this one has not connected to.
    /// False: an entry made by hand would be called unsigned.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Create_EntryNotConnected_Throws(bool hasIdentity, bool blankId)
    {
        var server = Connected(ClientStubServer.Url);
        server.Identity = hasIdentity ? new ConnectionIdentity { ServerId = blankId ? string.Empty : PeerId, Accepted = blankId } : null;

        var failure = Assert.Throws<ArgumentException>(() => _factory.Create(server));

        Assert.Contains("is not connected", failure.Message, StringComparison.Ordinal);
        Assert.Empty(_handlerNames);
    }

    /// <summary>
    /// An address the SSRF guard refuses builds no client and opens no handler.
    /// True: a bad Server URL is refused before anything is sent to it.
    /// False: a request could go in plain HTTP to a public host, or to an address the entry forbids.
    /// </summary>
    [Theory]
    [InlineData("http://203.0.113.5:8096", true)]
    [InlineData("https://10.0.0.5:8920", false)]
    [InlineData("ftp://peer.example", true)]
    [InlineData("not a url", true)]
    [InlineData("", true)]
    public void Create_AddressRefusedByTheGuard_Throws(string url, bool allowPrivateNetwork)
    {
        var server = Connected(url);
        server.AllowPrivateNetwork = allowPrivateNetwork;

        var failure = Assert.Throws<ArgumentException>(() => _factory.Create(server));

        Assert.StartsWith("Invalid source server URL: ", failure.Message, StringComparison.Ordinal);
        Assert.Empty(_handlerNames);
    }

    /// <summary>
    /// The private network setting of the address called picks which guarded handler chain a request goes through.
    /// True: an entry that disallows private addresses has every resolved address checked at connect time.
    /// False: a public name that resolves to a private address would be called.
    /// </summary>
    [Theory]
    [InlineData(true, SourceServerClient.HttpClientName)]
    [InlineData(false, SourceServerClient.PublicHttpClientName)]
    public async Task Create_PrivateNetworkSetting_PicksTheNamedChain(bool allowPrivateNetwork, string expectedName)
    {
        var server = Connected(ClientStubServer.Url);
        server.AllowPrivateNetwork = allowPrivateNetwork;

        using var client = _factory.Create(server);
        await client.GetPeerCapabilitiesAsync();

        Assert.Equal(expectedName, Assert.Single(_sentThrough));
    }

    /// <summary>
    /// A request whose Server URL cannot be reached moves on to the next alternative URL.
    /// True: a connection keeps working through its backup address.
    /// False: every call would fail while the main address is down.
    /// </summary>
    [Fact]
    public async Task Create_ServerUrlDown_UsesTheAlternative()
    {
        var server = Connected("http://down.test");
        server.AlternativeUrls.Add(new AlternativeUrl { Url = ClientStubServer.Url, AllowPrivateNetwork = true });
        _refuseHost = "down.test";

        using var client = _factory.Create(server);
        await client.GetPeerCapabilitiesAsync();

        Assert.Equal(new Uri(ClientStubServer.Url).Host, Assert.Single(_hostsAnswered));
    }

    /// <summary>
    /// Every request names the entry's connection, so the signing handler in the chain signs it, and carries the plugin version and no Jellyfin credential.
    /// True: each call to the other server is signed with this connection's keys.
    /// False: a request would leave unsigned, or signed for another connection, and be refused.
    /// </summary>
    [Fact]
    public async Task Create_EveryRequest_NamesTheConnection()
    {
        using var client = _factory.Create(Connected(ClientStubServer.Url + "/"));

        await client.GetPeerCapabilitiesAsync();
        await client.GetLibrariesAsync();

        Assert.Equal(2, _named.Count);
        Assert.All(_named, keys => Assert.Equal((PeerId, true), (keys!.ServerId, keys.Accepted)));
        Assert.Equal(ClientStubServer.Url, client.ServerUrl);
    }

    private static SourceServer Connected(string url) => new()
    {
        Key = "a",
        Url = url,
        Identity = new ConnectionIdentity { ServerId = PeerId, Accepted = true },
    };

    private IHttpMessageHandlerFactory Handlers()
    {
        var (factory, stub) = InterfaceStub.Create<IHttpMessageHandlerFactory>();
        stub.Answer(nameof(IHttpMessageHandlerFactory.CreateHandler), args =>
        {
            var name = (string)args[0]!;
            _handlerNames.Add(name);
            return new StubHandler(request =>
            {
                if (request.RequestUri!.Host == _refuseHost)
                {
                    throw new HttpRequestException(HttpRequestError.ConnectionError, "refused");
                }

                _sentThrough.Add(name);
                _hostsAnswered.Add(request.RequestUri.Host);
                _named.Add(request.Options.TryGetValue(ZooidSigningHandler.Connection, out var keys) ? keys : null);
                Assert.Null(request.Headers.Authorization);
                Assert.Equal(_config.PluginVersion, request.Headers.TryGetValues(HintProtocol.VersionHeader, out var version) ? string.Join(",", version) : _config.PluginVersion);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
        });
        return factory;
    }
}
