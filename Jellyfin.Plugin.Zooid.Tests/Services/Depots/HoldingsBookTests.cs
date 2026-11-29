using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// The holdings book must send each holder the vouches of this server's sources, keep each connection's last answer, forget a connection that holds nothing, and find holders of a file by its source, item, and size.
/// </summary>
public sealed class HoldingsBookTests : IDisposable
{
    private const string FileId = "100-abc";

    private readonly FakeConfigManager _config = new();
    private readonly ManualTimeProvider _time = new();
    private readonly IdentityStore _self = TestIdentity.Create();
    private readonly Dictionary<string, ServerIdentity> _identities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);
    private readonly List<(string Host, HoldingsRequest Request)> _asked = new();
    private readonly StubHandler _handler;

    /// <summary>
    /// Initializes a new instance of the <see cref="HoldingsBookTests"/> class, with two connections, a depot and a server.
    /// </summary>
    public HoldingsBookTests()
    {
        _handler = new StubHandler(request =>
        {
            var host = request.RequestUri!.Host;
            if (request.RequestUri.AbsolutePath == SourceServerClient.VouchPath)
            {
                return Json(new PeerVouch { Vouch = ConnectionVouch.Make(_identities[host], _self.ServerId(), _time.GetUtcNow()) });
            }

            _asked.Add((host, JsonSerializer.Deserialize<HoldingsRequest>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!));
            return _answers.TryGetValue(host, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        _config.Configuration.Servers.Add(Server("depot"));
        _config.Configuration.Servers.Add(Server("home"));
    }

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();

    private SourceServer Server(string key)
    {
        var identity = TestIdentity.Create().Get();
        _identities[key] = identity;
        var id = PublicIdentity.Of(identity);
        return new() { Key = key, Url = "http://" + key, Identity = new ConnectionIdentity { ServerId = id.ServerId, SigningPublicKey = id.SigningPublicKey, Accepted = true } };
    }

    private string Id(string key) => PublicIdentity.Of(_identities[key]).ServerId;

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Holdings(params HeldFile[] files)
        => Json(new PoolHoldings { PoolBytes = 500, ReaderRating = ReaderRating.High, Titles = { new HeldTitle { TitleId = "SRC|/films/A", Files = files.ToList() } } });

    private HoldingsBook Book()
    {
        var clients = new LinkStubClientFactory(_handler);
        return new(_config, clients, new VouchCollector(_config, clients, _self, _time, NullLogger<VouchCollector>.Instance), NullLogger<HoldingsBook>.Instance);
    }

    /// <summary>
    /// A holder of a file is found by its source, item, and size, with the File ID it holds and how it rates this server.
    /// True: a play can stream from a holder without asking around.
    /// False: no holder would ever stand in, or one holding another version would.
    /// </summary>
    [Fact]
    public async Task Holders_FindsByItemAndSize()
    {
        _answers["depot"] = () => Holdings(new HeldFile { SourceServerId = "SRC", SourceItemId = "item1", FileId = FileId });
        var book = Book();

        await book.RefreshAsync(CancellationToken.None);

        var holder = Assert.Single(book.Holders("SRC", "item1", 100));
        Assert.Equal(("depot", FileId, ReaderRating.High), (holder.Server.Key, holder.FileId, holder.Rating));
        Assert.Empty(book.Holders("SRC", "item1", 99));
        Assert.Empty(book.Holders("OTHER", "item1", 100));
        Assert.Empty(book.Holders("SRC", "item1", 0));
        Assert.Equal(new[] { Id("depot") }, book.All().Keys);
    }

    /// <summary>
    /// Each connection that is on is asked, with the vouch of every other source this server pulls from, and never its own.
    /// True: a holder can check which sources' titles it may tell this server about.
    /// False: a holder would answer nothing of what this server links, or be asked with a vouch it has no use for.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_SendsTheSourcesVouches()
    {
        _config.Configuration.Servers.Add(new SourceServer { Key = "off", Url = "http://off", IsEnabled = false, Identity = new ConnectionIdentity { ServerId = "OFF", Accepted = true } });

        await Book().RefreshAsync(CancellationToken.None);

        Assert.Equal(new[] { "depot", "home" }, _asked.Select(a => a.Host).Order(StringComparer.Ordinal));
        var toDepot = Assert.Single(_asked.Single(a => a.Host == "depot").Request.Vouches);
        var toHome = Assert.Single(_asked.Single(a => a.Host == "home").Request.Vouches);
        Assert.Equal(Id("home"), toDepot.ServerId);
        Assert.Equal(Id("depot"), toHome.ServerId);
        Assert.True(ConnectionVouch.Check(toDepot.Vouch, Id("home"), PublicIdentity.Of(_identities["home"]).SigningPublicKey, _self.ServerId(), _time.GetUtcNow()));
    }

    /// <summary>
    /// A connection that fails keeps what it last said, and one that answers with no pool is forgotten.
    /// True: a holder briefly down keeps standing in, and one that turned its pool off stops.
    /// False: a flaky holder would vanish each run, or a gone pool would be asked for files forever.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_KeepsOnFailure_ForgetsOnNoPool()
    {
        _answers["depot"] = () => Holdings(new HeldFile { SourceServerId = "SRC", SourceItemId = "item1", FileId = FileId });
        var book = Book();
        await book.RefreshAsync(CancellationToken.None);

        _answers["depot"] = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await book.RefreshAsync(CancellationToken.None);
        Assert.Single(book.Holders("SRC", "item1", 100));

        _answers["depot"] = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        await book.RefreshAsync(CancellationToken.None);
        Assert.Empty(book.Holders("SRC", "item1", 100));
    }

    /// <summary>
    /// A holder whose connection is turned off is not used, and a file with a malformed File ID is not indexed.
    /// True: a connection the admin turned off serves nothing here.
    /// False: plays would stream from a server the admin cut off.
    /// </summary>
    [Fact]
    public async Task Holders_LeavesOutOffConnectionsAndBadIds()
    {
        _answers["depot"] = () => Holdings(new HeldFile { SourceServerId = "SRC", SourceItemId = "item1", FileId = FileId }, new HeldFile { SourceServerId = "SRC", SourceItemId = "item2", FileId = "bad" });
        var book = Book();
        await book.RefreshAsync(CancellationToken.None);

        _config.Configuration.Servers[0].IsEnabled = false;

        Assert.Empty(book.Holders("SRC", "item1", 100));
        Assert.Empty(book.Holders("SRC", "item2", 3));
    }
}
