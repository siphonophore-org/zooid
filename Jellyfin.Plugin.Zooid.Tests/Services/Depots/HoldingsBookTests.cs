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
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// The holdings book must keep each connection's last answer, forget a connection that holds nothing, and find holders of a file by its source, item, and size.
/// </summary>
public sealed class HoldingsBookTests : IDisposable
{
    private const string FileId = "100-abc";

    private readonly FakeConfigManager _config = new();
    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);
    private readonly List<Uri> _asked = new();
    private readonly StubHandler _handler;

    /// <summary>
    /// Initializes a new instance of the <see cref="HoldingsBookTests"/> class, with two connections, a depot and a server.
    /// </summary>
    public HoldingsBookTests()
    {
        _handler = new StubHandler(request =>
        {
            _asked.Add(request.RequestUri!);
            return _answers.TryGetValue(request.RequestUri!.Host, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        _config.Configuration.Servers.Add(Server("depot", "DEPOT"));
        _config.Configuration.Servers.Add(Server("home", "HOME"));
    }

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();

    private static SourceServer Server(string key, string id) => new() { Key = key, Url = "http://" + key, Identity = new ConnectionIdentity { ServerId = id, Accepted = true } };

    private static HttpResponseMessage Holdings(params HeldFile[] files) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new PoolHoldings { PoolBytes = 500, ReaderRating = ReaderRating.High, Titles = { new HeldTitle { TitleId = "SRC|/films/A", Files = files.ToList() } } }), Encoding.UTF8, "application/json")
    };

    private HoldingsBook Book() => new(_config, new LinkStubClientFactory(_handler), NullLogger<HoldingsBook>.Instance);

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
        Assert.Equal(new[] { "DEPOT" }, book.All().Keys);
    }

    /// <summary>
    /// Each holder is asked with the server IDs of every connection that is on, so it can answer titles from those sources.
    /// True: a holder tells this server what it holds from the sources this server links from.
    /// False: a holder would answer nothing of what this server links, or every title it holds from anyone.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_NamesThisServersSources()
    {
        _config.Configuration.Servers.Add(new SourceServer { Key = "off", Url = "http://off", IsEnabled = false, Identity = new ConnectionIdentity { ServerId = "OFF", Accepted = true } });

        await Book().RefreshAsync(CancellationToken.None);

        Assert.Equal(new[] { "depot", "home" }, _asked.Select(u => u.Host).Order(StringComparer.Ordinal));
        Assert.All(_asked, u => Assert.Equal("?sources=DEPOT,HOME", u.Query));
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
