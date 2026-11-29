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
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// The vouch collector must gather a checked vouch from each source this server pulls content from, keep it until shortly before it ends, and give none for a source it cannot reach.
/// </summary>
public sealed class VouchCollectorTests : IDisposable
{
    private readonly FakeConfigManager _config = new();
    private readonly ManualTimeProvider _time = new();
    private readonly IdentityStore _self = TestIdentity.Create();
    private readonly ServerIdentity _source = TestIdentity.Create().Get();
    private readonly ServerIdentity _second = TestIdentity.Create().Get();
    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);
    private readonly List<string> _asked = new();
    private readonly StubHandler _handler;
    private readonly VouchCollector _collector;

    /// <summary>
    /// Initializes a new instance of the <see cref="VouchCollectorTests"/> class, with two sources this server pulls from, each answering with a good vouch.
    /// </summary>
    public VouchCollectorTests()
    {
        _handler = new StubHandler(request =>
        {
            var host = request.RequestUri!.Host;

            // Sources are asked in parallel.
            lock (_asked)
            {
                _asked.Add(host);
            }

            Assert.Equal(SourceServerClient.VouchPath, request.RequestUri.AbsolutePath);
            return _answers.TryGetValue(host, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        _config.Configuration.Servers.Add(Server("source", _source));
        _config.Configuration.Servers.Add(Server("second", _second));
        _answers["source"] = () => Vouch(ConnectionVouch.Make(_source, _self.ServerId(), _time.GetUtcNow()));
        _answers["second"] = () => Vouch(ConnectionVouch.Make(_second, _self.ServerId(), _time.GetUtcNow()));
        _collector = new VouchCollector(_config, new LinkStubClientFactory(_handler), _self, _time, NullLogger<VouchCollector>.Instance);
    }

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();

    private static SourceServer Server(string key, ServerIdentity identity, ServerMode mode = ServerMode.Pull)
    {
        var id = PublicIdentity.Of(identity);
        return new SourceServer { Key = key, Url = "http://" + key, Mode = mode, Identity = new ConnectionIdentity { ServerId = id.ServerId, SigningPublicKey = id.SigningPublicKey, Accepted = true } };
    }

    private static HttpResponseMessage Vouch(string vouch) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new PeerVouch { Vouch = vouch }), Encoding.UTF8, "application/json")
    };

    /// <summary>
    /// Each source this server pulls content from gives its vouch, and a source it only pushes to, or that does not carry Content, is not asked.
    /// True: holders are shown a vouch for each source this server could link from.
    /// False: holders would leave out titles this server links, or sources this server only sends to would be asked for nothing.
    /// </summary>
    [Fact]
    public async Task GatherAsync_AsksEachPullSource()
    {
        var pushed = TestIdentity.Create().Get();
        var noContent = TestIdentity.Create().Get();
        _config.Configuration.Servers.Add(Server("pushed", pushed, ServerMode.Push));
        var off = Server("nocontent", noContent, ServerMode.Sync);
        off.SyncContent = false;
        _config.Configuration.Servers.Add(off);

        var vouches = await _collector.GatherAsync(CancellationToken.None);

        Assert.Equal(new[] { PublicIdentity.Of(_source).ServerId, PublicIdentity.Of(_second).ServerId }, vouches.Select(v => v.ServerId));
        Assert.All(vouches, v => Assert.NotNull(ConnectionVouch.ExpiresOf(v.Vouch)));
        Assert.Equal(new[] { "second", "source" }, _asked.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A vouch is kept and reused until shortly before it ends, and then asked for again.
    /// True: a source is asked about once an hour, and a vouch never reaches a holder about to run out.
    /// False: every holdings refresh would call every source, or holders would be shown vouches that just ended.
    /// </summary>
    [Fact]
    public async Task GatherAsync_KeepsUntilShortlyBeforeTheEnd()
    {
        var first = await _collector.GatherAsync(CancellationToken.None);
        _time.Advance(ConnectionVouch.Lifetime - VouchCollector.RefreshBefore - TimeSpan.FromSeconds(1));
        var kept = await _collector.GatherAsync(CancellationToken.None);
        Assert.Equal(2, _asked.Count);
        Assert.Equal(first.Select(v => v.Vouch), kept.Select(v => v.Vouch));

        _time.Advance(TimeSpan.FromSeconds(1));
        var renewed = await _collector.GatherAsync(CancellationToken.None);

        Assert.Equal(4, _asked.Count);
        Assert.NotEqual(first.Select(v => v.Vouch), renewed.Select(v => v.Vouch));
    }

    /// <summary>
    /// A source that cannot be reached when its vouch is due gives none, while the others still give theirs.
    /// True: one source that is down only hides its own titles.
    /// False: one source down would hide every title, or an old vouch would be shown past its time.
    /// </summary>
    [Fact]
    public async Task GatherAsync_UnreachableSource_GivesNoVouch()
    {
        await _collector.GatherAsync(CancellationToken.None);
        _answers["source"] = () => throw new HttpRequestException("down");
        _time.Advance(ConnectionVouch.Lifetime - VouchCollector.RefreshBefore);

        var vouches = await _collector.GatherAsync(CancellationToken.None);

        Assert.Equal(new[] { PublicIdentity.Of(_second).ServerId }, vouches.Select(v => v.ServerId));
    }

    /// <summary>
    /// A vouch that does not hold, signed by another key or about another server, is not kept.
    /// True: only a vouch a holder would accept is sent on.
    /// False: a broken source would make holders refuse titles without a trace here.
    /// </summary>
    [Fact]
    public async Task GatherAsync_VouchThatDoesNotHold_IsDropped()
    {
        _answers["source"] = () => Vouch(ConnectionVouch.Make(_second, _self.ServerId(), _time.GetUtcNow()));
        _answers["second"] = () => Vouch(ConnectionVouch.Make(_second, "someone else", _time.GetUtcNow()));

        var vouches = await _collector.GatherAsync(CancellationToken.None);

        Assert.Empty(vouches);
    }

    /// <summary>
    /// A source turned off here is forgotten, and asked again once it is back on.
    /// True: a disconnect or a turned off source leaves no vouch behind.
    /// False: a source this server cut off would keep being shown to holders.
    /// </summary>
    [Fact]
    public async Task GatherAsync_SourceTurnedOff_IsForgotten()
    {
        await _collector.GatherAsync(CancellationToken.None);
        _config.Configuration.Servers[0].IsEnabled = false;

        var without = await _collector.GatherAsync(CancellationToken.None);
        _config.Configuration.Servers[0].IsEnabled = true;
        var with = await _collector.GatherAsync(CancellationToken.None);

        Assert.Equal(new[] { PublicIdentity.Of(_second).ServerId }, without.Select(v => v.ServerId));
        Assert.Equal(2, with.Count);
        Assert.Equal(3, _asked.Count(h => h is "source" or "second"));
    }
}
