using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Peer;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Peer;

public sealed class PeerTransportSecurityTests : IDisposable
{
    private const string OriginId = "0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f";
    private static readonly Guid ItemId = Guid.Parse("11111111111111111111111111111111");
    private static readonly Guid UserId = Guid.Parse("22222222222222222222222222222222");

    private readonly string _tempDir;
    private readonly SyncDatabase _database;

    public PeerTransportSecurityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "zooid-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _tempDir);
    }

    public void Dispose()
    {
        _database.Dispose();
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ContentHint_ForAnItemOutsideEveryMappedRoot_IsDropped()
    {
        var config = new FakeConfigManager();
        config.Configuration.EnableContentSync = true;
        var handler = new ContentHintHandler(null!, config, null!, null!, NullLogger<ContentHintHandler>.Instance);
        using var client = ClientAnswering(ItemsJson("/media/private/secret.mkv"));

        var result = await handler.ApplyAsync(Hint(HintKind.Content, ItemId.ToString("N"), "/media/movies/claimed.mkv"), Origin(), client, CancellationToken.None);

        Assert.Equal(HintApplyOutcome.Dropped, result.Outcome);
        Assert.Contains("/media/private/secret.mkv", result.Reason, StringComparison.Ordinal);
        Assert.Contains("not in a library mapped here", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MetadataHint_ForAnItemOutsideEveryMappedRoot_IsDropped()
    {
        var config = new FakeConfigManager();
        config.Configuration.EnableMetadataSync = true;
        var handler = new ItemHintHandler(null!, config, TriageWithLocal(config, "/media/movies/claimed.mkv"), QueueSamples.Resolver(new FixedProvider(_database), config), null!, null!, NullLogger<ItemHintHandler>.Instance);
        using var client = ClientAnswering("{}");
        var prefetched = new Jellyfin.Sdk.Generated.Models.BaseItemDto { Id = ItemId, Path = "/media/private/secret.mkv" };

        var result = await handler.ApplyMetadataAsync(Hint(HintKind.Metadata, ItemId.ToString("N"), "/media/movies/claimed.mkv"), Origin(), client, CancellationToken.None, prefetched);

        Assert.Equal(HintApplyOutcome.Dropped, result.Outcome);
        Assert.Contains("not in a library mapped here", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedirectRefusingHandler_ThrowsOnRedirect()
    {
        using var handler = new RedirectRefusingHandler { InnerHandler = new StubHandler(_ => Redirect("https://elsewhere.example/steal?x=1")) };
        using var invoker = new HttpMessageInvoker(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://peer.example/Zooid/Peer/Status");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(request, CancellationToken.None));

        Assert.Equal(HttpStatusCode.Found, ex.StatusCode);
        Assert.Contains("https://elsewhere.example/steal", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("x=1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedirectRefusingHandler_PassesOtherAnswersThrough()
    {
        using var handler = new RedirectRefusingHandler { InnerHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified)) };
        using var invoker = new HttpMessageInvoker(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://peer.example/");

        using var response = await invoker.SendAsync(request, CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
    }

    [Fact]
    public async Task RegisteredClient_NeverFollowsARedirect()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var seen = new List<string>();
        var serving = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (HttpListenerException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                lock (seen)
                {
                    seen.Add(context.Request.Url!.AbsolutePath);
                }

                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = $"http://127.0.0.1:{port}/elsewhere";
                context.Response.Close();
            }
        });

        using var provider = RegisteredServices();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(SourceServerClient.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/Zooid/Peer/Status");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request));
        listener.Stop();
        await serving;

        Assert.Contains("/elsewhere", ex.Message, StringComparison.Ordinal);
        Assert.Single(seen);
        Assert.Equal("/Zooid/Peer/Status", seen[0]);
    }

    [Theory]
    [InlineData(SourceServerClient.HttpClientName)]
    [InlineData(SourceServerClient.PublicHttpClientName)]
    public async Task RegisteredClients_RefusePlainHttpToAPublicAddress(string clientName)
    {
        using var provider = RegisteredServices();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("http://203.0.113.10:8096/System/Info")));

        Assert.Contains(Siphonophore.Stolon.SsrfGuard.PlainHttpRefusal, Flatten(ex), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrivateClient_RefusesTheMetadataRangeAtConnectTime()
    {
        using var provider = RegisteredServices();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(SourceServerClient.HttpClientName);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("http://169.254.169.254/latest")));

        Assert.Contains("link local", Flatten(ex), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://203.0.113.10:8096", true)]
    [InlineData("http://[2001:db8::1]:8096", true)]
    [InlineData("http://jellyfin.example.com", false)]
    [InlineData("http://203.0.113.10:8096", false)]
    public void Validator_RefusesPlainHttpToPublicServers(string url, bool allowPrivateNetwork)
    {
        Assert.Contains(Siphonophore.Stolon.SsrfGuard.PlainHttpRefusal, ConfigurationUtilities.ValidateServerUrlForSsrf(url, allowPrivateNetwork) ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8096")]
    [InlineData("http://10.0.0.5:8096")]
    [InlineData("http://172.20.1.2:8096")]
    [InlineData("http://192.168.1.10:8096")]
    [InlineData("http://100.101.102.103:8096")]
    [InlineData("http://[fd7a:115c:a1e0::1]:8096")]
    [InlineData("http://jellyfin:8096")]
    public void Validator_AllowsPlainHttpOnPrivateNetworks(string url)
    {
        Assert.Null(ConfigurationUtilities.ValidateServerUrlForSsrf(url, allowPrivateNetwork: true));
    }

    [Theory]
    [InlineData("https://203.0.113.10:8096", true)]
    [InlineData("https://jellyfin.example.com", false)]
    public void Validator_AllowsHttpsToPublicServers(string url, bool allowPrivateNetwork)
    {
        Assert.Null(ConfigurationUtilities.ValidateServerUrlForSsrf(url, allowPrivateNetwork));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("192.168.0.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("::ffff:10.1.1.1", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("2001:db8::1", false)]
    public void AllowsPlainHttp_CoversLoopbackPrivateAndTailnetRanges(string address, bool expected)
    {
        Assert.Equal(expected, Siphonophore.Stolon.SsrfGuard.IsPrivateOrLoopback(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task ResolvingValidator_AllowsPlainHttpToALoopbackName()
    {
        Assert.Null(await ConfigurationUtilities.ValidateServerUrlForSsrfAsync("http://localhost:8096", allowPrivateNetwork: true));
    }

    [Fact]
    public void Queue_FromAnUnsignedSender_IsAlwaysRefused()
    {
        var config = new FakeConfigManager();
        var origin = Origin();
        origin.Mode = ServerMode.Sync;
        config.Configuration.Servers.Add(origin);
        var controller = PeerControllerFor(config, signed: false);

        var result = controller.Queue(new QueueRequest { SenderServerId = OriginId, Items = new List<SyncHint>() });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(result.Result).StatusCode);
    }

    [Fact]
    public void Queue_FromASignedSender_PassesTheSenderCheck()
    {
        var config = new FakeConfigManager();
        var origin = Origin();
        origin.Mode = ServerMode.Push;
        config.Configuration.Servers.Add(origin);
        var controller = PeerControllerFor(config, signed: true);

        var result = controller.Queue(new QueueRequest { SenderServerId = OriginId, Items = new List<SyncHint>() });

        Assert.IsType<ConflictObjectResult>(result.Result);
    }

    [Fact]
    public void EveryPeerRouteButCapabilities_RequiresACompatibleProtocol()
    {
        var actions = new[] { typeof(PeerController) }
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any())
            .ToList();
        Assert.NotEmpty(actions);
        foreach (var action in actions)
        {
            var guarded = action.GetCustomAttribute<RequireCompatibleProtocolAttribute>() is not null;
            Assert.True(guarded == (action.Name != nameof(PeerController.GetCapabilities)), $"{action.DeclaringType!.Name}.{action.Name}");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.0.0.1")]
    public void VersionFilter_RefusesAMissingOrDifferentVersion(string? presented)
    {
        var context = FilterContext(presented);

        new RequireCompatibleProtocolAttribute().OnActionExecuting(context);

        var refusal = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(HintProtocol.VersionMismatchStatus, refusal.StatusCode);
        Assert.Contains("0.0.0-test", (string)refusal.Value!, StringComparison.Ordinal);
        Assert.Contains("same version", (string)refusal.Value!, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionFilter_LetsTheSameVersionThrough()
    {
        var context = FilterContext("0.0.0-test");

        new RequireCompatibleProtocolAttribute().OnActionExecuting(context);

        Assert.Null(context.Result);
    }

    [Theory]
    [InlineData("12.2.5.0", "12.2.5.0", true)]
    [InlineData(" 12.2.5.0 ", "12.2.5.0", true)]
    [InlineData("12.2.5.0", "12.2.5.1", false)]
    [InlineData(null, "12.2.5.0", false)]
    [InlineData("", "", false)]
    public void SameVersion_IsExact(string? a, string? b, bool expected)
    {
        Assert.Equal(expected, HintProtocol.SameVersion(a, b));
    }

    [Fact]
    public void VersionFilter_LetsAnotherPluginVersionOnTheSameProtocolThrough()
    {
        var context = FilterContext("0.0.0.1", HintProtocol.ProtocolVersion, HintProtocol.MinProtocolVersion);

        new RequireCompatibleProtocolAttribute().OnActionExecuting(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void VersionFilter_RefusesAProtocolThisBuildNoLongerSpeaks()
    {
        var context = FilterContext("0.0.0.1", HintProtocol.MinProtocolVersion - 1, HintProtocol.MinProtocolVersion - 1);

        new RequireCompatibleProtocolAttribute().OnActionExecuting(context);

        var refusal = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(HintProtocol.VersionMismatchStatus, refusal.StatusCode);
        Assert.Contains("protocol", (string)refusal.Value!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(0, 0, false)]
    public void Compatible_NeedsTheProtocolsToOverlap(int peerProtocol, int peerMin, bool expected)
    {
        // This build speaks protocol 1 down to 1.
        Assert.Equal(1, HintProtocol.ProtocolVersion);
        Assert.Equal(1, HintProtocol.MinProtocolVersion);
        Assert.Equal(expected, HintProtocol.Compatible(peerProtocol, peerMin, "9.9.9.9", "12.2.5.0"));
    }

    [Theory]
    [InlineData("12.2.5.0", true)]
    [InlineData("12.2.5.1", false)]
    [InlineData(null, false)]
    public void Compatible_WithoutAProtocol_FallsBackToTheExactVersion(string? peerVersion, bool expected)
    {
        Assert.Equal(expected, HintProtocol.Compatible(null, null, peerVersion, "12.2.5.0"));
    }
    [Fact]
    public void Delivery_PausesAPeerOnAnotherVersion_WithItsReason()
    {
        Assert.Equal(DeliveryOutcome.PausePeer, HintDelivery.Classify(HintProtocol.VersionMismatchStatus));
        Assert.Equal("both differ", HintDelivery.PauseReason(HintProtocol.VersionMismatchStatus, "both differ"));
    }

    [Fact]
    public async Task PeerCalls_CarryThisServersVersion()
    {
        string? sent = null;
        var http = new HttpClient(new StubHandler(request =>
        {
            sent = request.Headers.TryGetValues(HintProtocol.VersionHeader, out var values) ? values.Single() : null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"PluginVersion\":\"0\"}", Encoding.UTF8, "application/json") };
        }));
        using var client = new SourceServerClient(NullLogger<SourceServerClient>.Instance, http, "https://peer.example", "12.2.5.0");

        await client.GetPeerCapabilitiesAsync();

        Assert.Equal("12.2.5.0", sent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(OriginId)]
    public void Status_Unsigned_IsRefused(string? named)
    {
        var config = new FakeConfigManager();
        config.Configuration.Servers.Add(Origin());
        var controller = PeerControllerFor(config, signed: false);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(controller.Status(named).Result).StatusCode);
    }

    [Fact]
    public void Status_SignedByAServerThisOneDoesNotList_IsRefused()
    {
        var controller = PeerControllerFor(new FakeConfigManager(), signed: true);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(controller.Status(OriginId).Result).StatusCode);
    }

    private static Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext FilterContext(string? presented, int? protocol = null, int? minProtocol = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPluginConfigurationManager>(new FakeConfigManager());
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        if (presented is not null)
        {
            http.Request.Headers[HintProtocol.VersionHeader] = presented;
        }

        if (protocol is not null)
        {
            http.Request.Headers[Jellyfin.Plugin.Zooid.Services.Connections.RequestSignature.ProtocolHeader] = protocol.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (minProtocol is not null)
        {
            http.Request.Headers[Jellyfin.Plugin.Zooid.Services.Connections.RequestSignature.MinProtocolHeader] = minProtocol.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var action = new Microsoft.AspNetCore.Mvc.ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        return new Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext(action, new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>(), new Dictionary<string, object?>(), null!);
    }

    private HintTriage TriageWithLocal(FakeConfigManager config, string originPath)
    {
        var local = new FakeLocalItems();
        local.Add(Jellyfin.Plugin.Zooid.Utilities.PathUtilities.TranslatePath(originPath, "/media/movies", "/local/movies"));
        return new HintTriage(config, local, new VersionStore(new FixedProvider(_database), NullLogger<VersionStore>.Instance));
    }

    private sealed class FakeLocalItems : ILocalItems
    {
        private readonly Dictionary<string, MediaBrowser.Controller.Entities.BaseItem> _byPath = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string path) => _byPath[path] = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = path };

        public MediaBrowser.Controller.Entities.BaseItem? FindByPath(string path) => _byPath.TryGetValue(path, out var item) ? item : null;

        public MediaBrowser.Controller.Entities.Person? GetPerson(string name) => null;
    }

    private PeerController PeerControllerFor(FakeConfigManager config, bool signed)
    {
        var identity = new Jellyfin.Plugin.Zooid.Services.Connections.IdentityStore(Path.Combine(_tempDir, "identity"), new SecretProtector("tests", NullLogger.Instance), TimeProvider.System, NullLogger<Jellyfin.Plugin.Zooid.Services.Connections.IdentityStore>.Instance);
        var book = new Jellyfin.Plugin.Zooid.Services.Connections.ConnectionBook(config, new Jellyfin.Plugin.Zooid.Services.Connections.PairKeyCache(identity), NullLogger<Jellyfin.Plugin.Zooid.Services.Connections.ConnectionBook>.Instance);
        var services = new ServiceCollection().AddSingleton<IPluginConfigurationManager>(config).AddSingleton(book).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        if (signed)
        {
            http.Items[ZooidSignedFilter.ConnectionItem] = new Jellyfin.Plugin.Zooid.Services.Connections.ConnectionKeys(OriginId, string.Empty, string.Empty, string.Empty, 0, null, true, true, Array.Empty<string>());
        }

        return new PeerController(config, null!, null!, null!, null!, null!, null!, null!, null!, null!, NullLogger<PeerController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static SourceServer Origin() => new()
    {
        Key = "origin",
        Name = "Origin",
        Url = "http://origin:8096",
        ServerId = OriginId,
        Identity = new ConnectionIdentity { ServerId = OriginId, Accepted = true },
        LibraryMappings =
        {
            new LibraryMapping { SourceLibraryId = "lib", SourceRootPath = "/media/movies", LocalLibraryId = "local", LocalRootPath = "/local/movies" }
        },
        UserMappings =
        {
            new UserMapping { SourceUserId = UserId.ToString("N"), LocalUserId = Guid.NewGuid().ToString("N") }
        }
    };

    private static InboundHint Hint(HintKind kind, string key, string itemPath) => new()
    {
        HintId = OriginId + ":1",
        OriginServerId = OriginId,
        Kind = kind,
        Key = key,
        ItemPath = itemPath
    };

    private static string ItemsJson(string path)
        => "{\"Items\":[{\"Id\":\"" + ItemId.ToString("D") + "\",\"Name\":\"Secret\",\"Path\":\"" + path + "\"}],\"TotalRecordCount\":1,\"StartIndex\":0}";

    private static SourceServerClient ClientAnswering(string json)
    {
        var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        return new SourceServerClient(NullLogger<SourceServerClient>.Instance, http, "http://origin:8096", "0");
    }

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private static ServiceProvider RegisteredServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new PluginServiceRegistrator().RegisterServices(services, null!);
        return services.BuildServiceProvider();
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string Flatten(Exception ex)
    {
        var text = new StringBuilder();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            text.Append(e.Message).Append(' ');
        }

        return text.ToString();
    }

}
