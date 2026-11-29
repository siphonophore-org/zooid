using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// A source counts for a holdings caller only when it is a connection here and says the caller is its connection, and each answer is kept for 10 minutes while a failure is not kept.
/// </summary>
public sealed class SourceVouchesTests : IDisposable
{
    private const string Caller = "caller-id";
    private const string Source = "source-id";

    private readonly ControllerTestHarness _harness = new();
    private readonly ManualTimeProvider _time = new();
    private readonly SourceVouches _vouches;
    private Func<HttpRequestMessage, HttpResponseMessage> _answer = _ => Answer(true);

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceVouchesTests"/> class, with one source connected here.
    /// </summary>
    public SourceVouchesTests()
    {
        _harness.Config.Configuration.Servers.Add(Server("source", Source, "http://127.0.0.1:8097"));
        _harness.Peer = request => _answer(request);
        _vouches = new SourceVouches(_harness.Config, _harness.Clients, _time, NullLogger<SourceVouches>.Instance);
    }

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// A source that says yes is kept, and the call names the caller.
    /// True: a caller connected to the source sees what is held from it.
    /// False: a linking server could never find a holder of its source's files.
    /// </summary>
    [Fact]
    public async Task VouchedAsync_SourceSaysYes_IsKept()
    {
        string? query = null;
        _answer = request =>
        {
            query = request.RequestUri!.Query;
            return Answer(true);
        };

        var vouched = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);

        Assert.Equal(new[] { Source }, vouched);
        Assert.Equal("?serverId=" + Caller, query);
    }

    /// <summary>
    /// A source that says no is dropped.
    /// True: a caller that only claims to know a source learns nothing held from it.
    /// False: any connection could list what is held from any server by naming it.
    /// </summary>
    [Fact]
    public async Task VouchedAsync_SourceSaysNo_IsDropped()
    {
        _answer = _ => Answer(false);

        var vouched = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);

        Assert.Empty(vouched);
    }

    /// <summary>
    /// A source that is not an accepted connection that is on here is dropped without a call, and the caller is never asked about itself.
    /// True: the holder calls only its own connections.
    /// False: a caller could make the holder call servers it does not know, or trust one it turned off.
    /// </summary>
    [Fact]
    public async Task VouchedAsync_NotAConnectionHere_IsDroppedWithoutAsking()
    {
        var off = Server("off", "off-id", "http://127.0.0.1:8098");
        off.IsEnabled = false;
        var waiting = Server("waiting", "waiting-id", "http://127.0.0.1:8099");
        waiting.Identity!.Accepted = false;
        _harness.Config.Configuration.Servers.AddRange(new[] { off, waiting });

        var vouched = await _vouches.VouchedAsync(Caller, new[] { "unknown-id", "off-id", "waiting-id", Caller, string.Empty }, CancellationToken.None);

        Assert.Empty(vouched);
        Assert.Empty(_harness.PeerPaths);
    }

    /// <summary>
    /// An answer, yes or no, is kept for 10 minutes, so a second request asks nothing, and a request after that asks again.
    /// True: a caller's every holdings read does not cost a call to each source.
    /// False: every holdings read would call every named source, or a source that cut the caller off would be trusted for good.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VouchedAsync_AnswerIsKeptForTenMinutes(bool answer)
    {
        _answer = _ => Answer(answer);

        var first = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);
        _time.Advance(SourceVouches.Keep - TimeSpan.FromSeconds(1));
        var kept = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);
        var callsWhileKept = _harness.PeerPaths.Count;
        _time.Advance(TimeSpan.FromSeconds(1));
        await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);

        Assert.Equal(first, kept);
        Assert.Equal(answer, kept.Contains(Source));
        Assert.Equal(1, callsWhileKept);
        Assert.Equal(new[] { SourceServerClient.VouchPath, SourceServerClient.VouchPath }, _harness.PeerPaths);
    }

    /// <summary>
    /// An answer for one caller is not used for another.
    /// True: a source that vouches for one server says nothing about the next.
    /// False: one connected caller would open the source's titles to every other caller.
    /// </summary>
    [Fact]
    public async Task VouchedAsync_AnswerIsKeptPerCaller()
    {
        await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);
        _answer = _ => Answer(false);

        var other = await _vouches.VouchedAsync("other-caller", new[] { Source }, CancellationToken.None);

        Assert.Empty(other);
        Assert.Equal(2, _harness.PeerPaths.Count);
    }

    /// <summary>
    /// A source that fails or refuses counts as no for that request and is asked again on the next.
    /// True: a source that was down vouches again once it is back.
    /// False: one dropped call would hide a source's titles from the caller for 10 minutes.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UpgradeRequired)]
    public async Task VouchedAsync_Failure_IsNotKept(HttpStatusCode status)
    {
        _answer = _ => new HttpResponseMessage(status);
        var failed = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);
        _answer = _ => throw new HttpRequestException("connection refused");
        var down = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);
        _answer = _ => Answer(true);

        var back = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);

        Assert.Empty(failed);
        Assert.Empty(down);
        Assert.Equal(new[] { Source }, back);
        Assert.Equal(3, _harness.PeerPaths.Count);
    }

    /// <summary>
    /// A client the factory refuses counts as no and is not kept.
    /// True: a source whose address is refused is dropped from that answer only.
    /// False: a refused address would throw out of the holdings route.
    /// </summary>
    [Fact]
    public async Task VouchedAsync_ClientRefused_IsDropped()
    {
        _harness.Clients.Refusal = "that address is not allowed";

        var refused = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);
        _harness.Clients.Refusal = null;
        var allowed = await _vouches.VouchedAsync(Caller, new[] { Source }, CancellationToken.None);

        Assert.Empty(refused);
        Assert.Equal(new[] { Source }, allowed);
    }

    /// <summary>
    /// A cancelled request throws instead of reading as a no.
    /// True: a caller that went away stops the asking.
    /// False: a cancelled request would be answered as if every source said no.
    /// </summary>
    [Fact]
    public async Task VouchedAsync_Cancelled_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _vouches.VouchedAsync(Caller, new[] { Source }, cancelled.Token));
    }

    private static HttpResponseMessage Answer(bool connected) => ControllerTestHarness.Json(connected ? "{\"Connected\":true}" : "{\"Connected\":false}");

    private static SourceServer Server(string key, string serverId, string url)
        => new() { Key = key, Name = key, Url = url, Identity = new ConnectionIdentity { ServerId = serverId, Accepted = true } };
}
