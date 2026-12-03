using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// The stream behind a link: a source that drops or stalls partway is picked up where it stopped, from
/// the same server or another that holds the file, and the probe's grant never reads a whole file.
/// </summary>
public class LinkStreamerTests
{
    private static readonly byte[] File = Enumerable.Range(0, 1000).Select(i => (byte)(i % 251)).ToArray();
    private static readonly LinkEntry Link = new("/media/Movies/Film.strm", "/media/Movies/Film.mkv", "aaaa", "a", 1000);

    /// <summary>
    /// A source that drops the stream partway is asked for the rest, and the player gets the whole file.
    /// True: a dropped connection between the servers does not interrupt playback.
    /// False: the player would see the stream end and have to start again.
    /// </summary>
    [Fact]
    public async Task Drop_Partway_IsPickedUpFromTheSameServer()
    {
        var peers = new Streams();
        peers["a"] = request => peers.Requests("a") == 1 ? Body(request, failAt: 400) : Body(request);
        var (context, body, aborted) = Request();

        var status = await Streamer(peers, new NoStandIn()).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false), "/src/Film.mkv");

        Assert.Equal(LinkStreamer.Written, status);
        Assert.Equal(File, body.ToArray());
        Assert.False(aborted());
        Assert.Equal("bytes=400-999", peers.Ranges["a"].Last());
    }

    /// <summary>
    /// A seek that drops partway asks for the rest of its own range, not the rest of the file.
    /// True: the player gets exactly the bytes it asked for.
    /// False: a resumed seek would send bytes past the range the player was promised.
    /// </summary>
    [Fact]
    public async Task Drop_InsideARange_ResumesWithinIt()
    {
        var peers = new Streams();
        peers["a"] = request => peers.Requests("a") == 1 ? Body(request, failAt: 50) : Body(request);
        var (context, body, _) = Request("bytes=200-499");

        await Streamer(peers, new NoStandIn()).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false), "/src/Film.mkv");

        Assert.Equal(File[200..500], body.ToArray());
        Assert.Equal(StatusCodes.Status206PartialContent, context.Response.StatusCode);
        Assert.Equal("bytes=250-499", peers.Ranges["a"].Last());
    }

    /// <summary>
    /// When the server that dropped the stream cannot send the rest, another that holds the file does,
    /// and the playback's later reads go to it.
    /// True: a source that dies mid-film hands over without the player noticing.
    /// False: the player would see the stream end although another server holds the file.
    /// </summary>
    [Fact]
    public async Task Drop_ServerGone_AnotherSendsTheRest()
    {
        var peers = new Streams();
        peers["a"] = request => peers.Requests("a") == 1 ? Body(request, failAt: 300) : throw new HttpRequestException("connection refused");
        peers["b"] = request => Body(request);
        var grants = new LinkGrants();
        var user = Guid.NewGuid();
        grants.Grant(Link.LinkId, user);
        var (context, body, aborted) = Request();

        await Streamer(peers, new StandIn(new LinkRoute("b", "bbbb")), grants).StreamAsync(context, Link, new LinkGrant(user, false), "/src/Film.mkv");

        Assert.Equal(File, body.ToArray());
        Assert.False(aborted());
        Assert.Equal(new LinkRoute("b", "bbbb"), grants.RouteFor(Link.LinkId, user));
    }

    /// <summary>
    /// A source that stops sending without closing the connection counts as dropped after a short
    /// wait, and the rest is asked for again.
    /// True: a hung source does not hold the player until it gives up.
    /// False: the stream would hang for as long as the player waits.
    /// </summary>
    [Fact]
    public async Task Stall_IsPickedUpLikeADrop()
    {
        var peers = new Streams();
        peers["a"] = request => peers.Requests("a") == 1 ? Body(request, failAt: 600, hang: true) : Body(request);
        var (context, body, _) = Request();

        await Streamer(peers, new NoStandIn(), stall: TimeSpan.FromMilliseconds(100)).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false), "/src/Film.mkv");

        Assert.Equal(File, body.ToArray());
    }

    /// <summary>
    /// A server that answers the request for the rest with something else, such as the whole file, is
    /// not used, and the connection is closed.
    /// True: the player never gets bytes from the wrong place in the file.
    /// False: a resumed stream could repeat or skip part of the file.
    /// </summary>
    [Fact]
    public async Task Drop_RestNotOffered_ClosesTheConnection()
    {
        var peers = new Streams();
        peers["a"] = request => peers.Requests("a") == 1 ? Body(request, failAt: 400) : Body(new HttpRequestMessage());
        var (context, body, aborted) = Request();

        await Streamer(peers, new NoStandIn()).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false), "/src/Film.mkv");

        Assert.Equal(File[..400], body.ToArray());
        Assert.True(aborted());
    }

    /// <summary>
    /// A stream that keeps dropping is given up after a few tries.
    /// True: a broken source cannot keep one request retrying forever.
    /// False: a read could loop on a source that drops every attempt.
    /// </summary>
    [Fact]
    public async Task Drop_Repeated_GivesUp()
    {
        var peers = new Streams();
        peers["a"] = request => Body(request, failAt: 10);
        var (context, _, aborted) = Request();

        await Streamer(peers, new NoStandIn()).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false), "/src/Film.mkv");

        Assert.True(aborted());
        Assert.Equal(1 + LinkStreamer.MaxResumes, peers.Requests("a"));
    }

    /// <summary>
    /// A server that did not answer a moment ago is not waited on again while another holds the file.
    /// True: reads go straight to the server that can send them.
    /// False: every read would wait on the dead server first.
    /// </summary>
    [Fact]
    public async Task Open_ServerThatJustFailed_IsPassedOver()
    {
        var peers = new Streams();
        peers["a"] = _ => throw new HttpRequestException("connection refused");
        peers["b"] = request => Body(request);
        var health = new LinkHealth();
        health.Failed("a");
        var (context, body, _) = Request();

        await Streamer(peers, new StandIn(new LinkRoute("b", "bbbb")), health: health).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false), "/src/Film.mkv");

        Assert.Equal(File, body.ToArray());
        Assert.Equal(0, peers.Requests("a"));
    }

    /// <summary>
    /// The probe's grant ends once it has read as much as a probe may.
    /// True: nothing else on this server reads whole files from the source under the probe's grant.
    /// False: any job that reads a new link would pull the entire file, uncounted by the source.
    /// </summary>
    [Fact]
    public void ProbeGrant_EndsAtItsBudget()
    {
        var grants = new LinkGrants();
        grants.GrantProbe("link");

        Assert.True(grants.SpendProbe("link", LinkGrants.ProbeBudget - 1));
        Assert.NotNull(grants.Use("link"));
        Assert.True(grants.SpendProbe("link", 1));
        Assert.Null(grants.Use("link"));
        Assert.False(grants.SpendProbe("link", 1));

        grants.GrantProbe("link");
        Assert.NotNull(grants.Use("link"));
    }

    /// <summary>
    /// A download asks the source with the download flag and is sent as an attachment under the copy's name, and a play is not.
    /// True: the source can check download permission, and the browser saves the film under its real name.
    /// False: the source would treat a download as a play, or the browser would show the file or save it unnamed.
    /// </summary>
    /// <param name="downloadName">The name a download is saved as, or null for a play.</param>
    [Theory]
    [InlineData("Film.mkv")]
    [InlineData(null)]
    public async Task Download_AsksAsADownloadAndNamesTheFile(string? downloadName)
    {
        var peers = new Streams();
        string? query = null;
        peers["a"] = request =>
        {
            query = request.RequestUri!.Query;
            return Body(request);
        };
        var (context, body, _) = Request();

        var status = await Streamer(peers, new NoStandIn()).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false, Download: downloadName is not null), "/src/Film.mkv", downloadName);

        Assert.Equal(LinkStreamer.Written, status);
        Assert.Equal(File, body.ToArray());
        Assert.Equal(downloadName is not null, query!.Contains("&download=true", StringComparison.Ordinal));
        Assert.Equal(downloadName is null ? string.Empty : "attachment; filename=Film.mkv; filename*=UTF-8''Film.mkv", context.Response.Headers.ContentDisposition.ToString());
    }

    /// <summary>
    /// A download whose source fails is handed to another server only after that server allows the download.
    /// True: a stand-in checks download permission as the first server did.
    /// False: a server that lets the user play but not download would send the file anyway.
    /// </summary>
    [Fact]
    public async Task Download_StandIn_IsAskedAboutTheDownload()
    {
        var peers = new Streams();
        peers["a"] = _ => throw new HttpRequestException("connection refused");
        peers["b"] = request => Body(request);
        var (context, body, _) = Request();

        await Streamer(peers, new DownloadOnlyStandIn(new LinkRoute("b", "bbbb"))).StreamAsync(context, Link, new LinkGrant(Guid.NewGuid(), false, Download: true), "/src/Film.mkv", "Film.mkv");

        Assert.Equal(File, body.ToArray());
    }

    private static readonly byte[] Large = Enumerable.Range(0, (Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize * 2) + (Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize / 2)).Select(i => (byte)(i % 253)).ToArray();

    /// <summary>
    /// A holder's pool file is asked for in whole pieces, each checked against the source's piece list, and the player gets exactly its range.
    /// True: a seek plays from a holder, and only bytes the source vouches for reach the player.
    /// False: a holder could send any bytes, or a seek would get the wrong part of the file.
    /// </summary>
    [Fact]
    public async Task Holder_StreamsCheckedPiecesOfTheRange()
    {
        using var peers = new PoolSourceHandler(Large);
        var link = Link with { LinkId = "11111111111111111111111111111111", Size = Large.Length };
        var route = new HolderRoute("d", link.LinkId, peers.Pieces.FileId);
        var streamer = HolderStreamer(peers, new NoStandIn());
        var start = Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize + 10;
        var end = (Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize * 2) + 5;
        var (context, body, _) = Request($"bytes={start}-{end}");

        await streamer.StreamAsync(context, link, new LinkGrant(Guid.NewGuid(), false, route), "/src/Film.mkv");
        var (again, _, _) = Request("bytes=0-9");
        await streamer.StreamAsync(again, link, new LinkGrant(Guid.NewGuid(), false, route), "/src/Film.mkv");

        Assert.Equal(Large[start..(end + 1)], body.ToArray());
        Assert.Equal(StatusCodes.Status206PartialContent, context.Response.StatusCode);
        Assert.Equal($"bytes {start}-{end}/{Large.Length}", context.Response.Headers["Content-Range"].ToString());
        var pool = peers.Requests.Where(r => r.Path.StartsWith(SourceServerClient.PoolFilePath, StringComparison.Ordinal)).ToList();
        Assert.Equal($"bytes={Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize}-{Large.Length - 1}", pool[0].Range);
        Assert.Single(peers.Requests, r => r.Path.StartsWith(SourceServerClient.PiecesPath, StringComparison.Ordinal));
    }

    /// <summary>
    /// A piece that does not match drops the holder for the play, and another server sends the rest from where the good pieces ended.
    /// True: a bad holder is caught and the play goes on without a wrong byte.
    /// False: a player would get corrupt bytes, or the play would stop.
    /// </summary>
    [Fact]
    public async Task Holder_BadPiece_AnotherSendsTheRest()
    {
        using var peers = new PoolSourceHandler(Large);
        var bad = (byte[])Large.Clone();
        bad[Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize + 1] ^= 1;
        peers.HolderData = bad;
        var link = Link with { LinkId = "11111111111111111111111111111111", Size = Large.Length };
        var grants = new LinkGrants();
        var user = Guid.NewGuid();
        grants.Grant(link.LinkId, user, new HolderRoute("d", link.LinkId, peers.Pieces.FileId));
        var (context, body, aborted) = Request();

        await HolderStreamer(peers, new StandIn(new LinkRoute("a", link.LinkId)), grants).StreamAsync(context, link, new LinkGrant(user, false, grants.RouteFor(link.LinkId, user)), "/src/Film.mkv");

        Assert.Equal(Large, body.ToArray());
        Assert.False(aborted());
        Assert.Equal(new LinkRoute("a", link.LinkId), grants.RouteFor(link.LinkId, user));
        Assert.Equal($"bytes={Jellyfin.Plugin.Zooid.Services.Files.PieceList.PieceSize}-{Large.Length - 1}", peers.Requests.Last(r => r.Path.StartsWith("/Zooid/Peer/Stream/", StringComparison.Ordinal)).Range);
    }

    /// <summary>
    /// A holder is not asked while the source sends no permit with its piece list, and the source plays the file instead.
    /// True: this server never asks a holder for a file its source did not let it read.
    /// False: the holder would refuse every read, or a play would stop.
    /// </summary>
    [Fact]
    public async Task Holder_NoPermit_IsNotAsked()
    {
        using var peers = new PoolSourceHandler(Large) { Permit = null };
        var link = Link with { LinkId = "11111111111111111111111111111111", Size = Large.Length };
        var (context, body, _) = Request();

        await HolderStreamer(peers, new StandIn(new LinkRoute("a", link.LinkId))).StreamAsync(context, link, new LinkGrant(Guid.NewGuid(), false, new HolderRoute("d", link.LinkId, peers.Pieces.FileId)), "/src/Film.mkv");

        Assert.Equal(Large, body.ToArray());
        Assert.DoesNotContain(peers.Requests, r => r.Path.StartsWith(SourceServerClient.PoolFilePath, StringComparison.Ordinal));
    }

    /// <summary>
    /// A holder is not used while the source has no piece list for the file, and the source plays it instead.
    /// True: nothing a source cannot vouch for reaches a player.
    /// False: a holder's unchecked bytes would play.
    /// </summary>
    [Fact]
    public async Task Holder_SourceHasNoPieceList_IsNotUsed()
    {
        using var peers = new PoolSourceHandler(Large) { PiecesPending = true };
        var link = Link with { LinkId = "11111111111111111111111111111111", Size = Large.Length };
        var (context, body, _) = Request();

        await HolderStreamer(peers, new StandIn(new LinkRoute("a", link.LinkId))).StreamAsync(context, link, new LinkGrant(Guid.NewGuid(), false, new HolderRoute("d", link.LinkId, peers.Pieces.FileId)), "/src/Film.mkv");

        Assert.Equal(Large, body.ToArray());
        Assert.DoesNotContain(peers.Requests, r => r.Path.StartsWith(SourceServerClient.PoolFilePath, StringComparison.Ordinal));
    }

    /// <summary>
    /// A holder that refuses hands the play to another server.
    /// True: a holder at its stream limit or out of Monthly data does not stop a play.
    /// False: the play would fail although its source can serve it.
    /// </summary>
    [Fact]
    public async Task Holder_Refuses_AnotherServes()
    {
        using var peers = new PoolSourceHandler(Large) { HolderStatus = HttpStatusCode.TooManyRequests };
        var link = Link with { LinkId = "11111111111111111111111111111111", Size = Large.Length };
        var (context, body, _) = Request("bytes=0-99");

        await HolderStreamer(peers, new StandIn(new LinkRoute("a", link.LinkId))).StreamAsync(context, link, new LinkGrant(Guid.NewGuid(), false, new HolderRoute("d", link.LinkId, peers.Pieces.FileId)), "/src/Film.mkv");

        Assert.Equal(Large[..100], body.ToArray());
    }

    /// <summary>
    /// The bytes a player asks for are read from one range, or the whole file with none, and a range that cannot be checked reads as none.
    /// True: a holder serves single ranges, open ended and suffix ones included.
    /// False: a multi range or one past the end would be served from bytes nobody checked.
    /// </summary>
    [Theory]
    [InlineData(null, 0L, 99L)]
    [InlineData("bytes=10-", 10L, 99L)]
    [InlineData("bytes=-10", 90L, 99L)]
    [InlineData("bytes=10-500", 10L, 99L)]
    [InlineData("bytes=0-1,5-6", -1L, -1L)]
    [InlineData("bytes=200-", -1L, -1L)]
    [InlineData("items=0-1", -1L, -1L)]
    public void WantedOf_ReadsOneRange(string? range, long start, long end)
    {
        var wanted = LinkStreamer.WantedOf(range, 100);

        Assert.Equal(start < 0 ? null : (start, end), wanted);
    }

    private static LinkStreamer HolderStreamer(PoolSourceHandler peers, ILinkAccess access, LinkGrants? grants = null)
    {
        var source = new SourceServer { Key = "a", Name = "a", Url = "http://a", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "SRC", Accepted = true } };
        var holder = new SourceServer { Key = "d", Name = "d", Url = "http://d", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { ServerId = "DEP", Accepted = true } };
        var config = new PluginConfiguration { Servers = { source, holder } };
        return new LinkStreamer(new FakeConfig(config), new LinkStubClientFactory(peers), access, grants ?? new LinkGrants(), new LinkHealth(), NullLogger<LinkStreamer>.Instance, LinkStreamer.StallTimeout);
    }

    private static LinkStreamer Streamer(Streams peers, ILinkAccess access, LinkGrants? grants = null, LinkHealth? health = null, TimeSpan? stall = null)
    {
        var host = TestIdentity.Create();
        var config = new PluginConfiguration { Servers = new[] { "a", "b" }.Select(key => new SourceServer { Key = key, Name = key, Url = $"http://{key}", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = true }, IsEnabled = true }).ToList() };
        return new LinkStreamer(new FakeConfig(config), new Factory(peers), access, grants ?? new LinkGrants(), health ?? new LinkHealth(), NullLogger<LinkStreamer>.Instance, stall ?? LinkStreamer.StallTimeout);
    }

    private static (HttpContext Context, MemoryStream Body, Func<bool> Aborted) Request(string? range = null)
    {
        var context = new DefaultHttpContext();
        var body = new MemoryStream();
        var lifetime = new Lifetime();
        context.Features.Set<IHttpRequestLifetimeFeature>(lifetime);
        context.Request.Method = "GET";
        context.Response.Body = body;
        if (range is not null)
        {
            context.Request.Headers.Range = range;
        }

        return (context, body, () => lifetime.WasAborted);
    }

    // The file, or the range of it a request asks for, optionally breaking or hanging partway through.
    private static HttpResponseMessage Body(HttpRequestMessage request, int failAt = -1, bool hang = false)
    {
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        var from = (int)(range?.From ?? 0);
        var to = (int)(range?.To ?? File.Length - 1);
        var content = new StreamContent(new Breaking(File[from..(to + 1)], failAt, hang));
        content.Headers.ContentLength = to - from + 1;
        if (range is not null)
        {
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, File.Length);
        }

        return new HttpResponseMessage(range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content };
    }

    private sealed class Streams : Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>>
    {
        public Dictionary<string, List<string?>> Ranges { get; } = new();

        public int Requests(string key) => Ranges.TryGetValue(key, out var seen) ? seen.Count : 0;
    }

    private sealed class Factory : ISourceServerClientFactory
    {
        private readonly Streams _peers;

        public Factory(Streams peers) => _peers = peers;

        public SourceServerClient Create(SourceServer server)
            => new(NullLogger<SourceServerClient>.Instance, new HttpClient(new Handler(_peers, server.Key)), server.Url, "0");
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Streams _peers;
        private readonly string _key;

        public Handler(Streams peers, string key)
        {
            _peers = peers;
            _key = key;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!_peers.Ranges.TryGetValue(_key, out var seen))
            {
                _peers.Ranges[_key] = seen = new List<string?>();
            }

            seen.Add(request.Headers.Range?.ToString());
            return Task.FromResult(_peers[_key](request));
        }
    }

    private sealed class Breaking : MemoryStream
    {
        private readonly int _failAt;
        private readonly bool _hang;

        public Breaking(byte[] data, int failAt, bool hang)
            : base(data)
        {
            _failAt = failAt;
            _hang = hang;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_failAt >= 0 && Position >= _failAt)
            {
                if (_hang)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                throw new IOException("the connection was reset");
            }

            var most = _failAt >= 0 ? (int)Math.Min(buffer.Length, _failAt - Position) : buffer.Length;
            return await base.ReadAsync(buffer[..most], cancellationToken);
        }
    }

    private sealed class Lifetime : IHttpRequestLifetimeFeature
    {
        public bool WasAborted { get; private set; }

        public CancellationToken RequestAborted { get; set; }

        public void Abort() => WasAborted = true;
    }

    private sealed class NoStandIn : ILinkAccess
    {
        public Task<LinkChoice> ChooseAsync(LinkEntry link, Guid? userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => Task.FromResult(new LinkChoice(null, "nobody else holds the file"));

        public Task<LinkChoice> ChooseForDownloadAsync(LinkEntry link, Guid userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => ChooseAsync(link, userId, skip, cancellationToken);
    }

    private sealed class StandIn : ILinkAccess
    {
        private readonly LinkRoute _route;

        public StandIn(LinkRoute route) => _route = route;

        public Task<LinkChoice> ChooseAsync(LinkEntry link, Guid? userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => Task.FromResult(new LinkChoice(skip?.Contains(_route.ServerKey, StringComparer.OrdinalIgnoreCase) == true ? null : _route, null));

        public Task<LinkChoice> ChooseForDownloadAsync(LinkEntry link, Guid userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => ChooseAsync(link, userId, skip, cancellationToken);
    }

    // Lets another server stand in only for a download, so a test can tell which question was asked.
    private sealed class DownloadOnlyStandIn : ILinkAccess
    {
        private readonly LinkRoute _route;

        public DownloadOnlyStandIn(LinkRoute route) => _route = route;

        public Task<LinkChoice> ChooseAsync(LinkEntry link, Guid? userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => Task.FromResult(new LinkChoice(null, "asked as a play"));

        public Task<LinkChoice> ChooseForDownloadAsync(LinkEntry link, Guid userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => Task.FromResult(new LinkChoice(_route, null));
    }

    private sealed class FakeConfig : IPluginConfigurationManager
    {
        public FakeConfig(PluginConfiguration configuration) => Configuration = configuration;

        public PluginConfiguration Configuration { get; }

        public string LocalServerName => string.Empty;

        public string PluginVersion => "0.0.0-test";

        public void ReplaceConfiguration(PluginConfiguration configuration)
        {
        }

        public void SaveConfiguration()
        {
        }

        public string GetTempDownloadPath() => string.Empty;
    }
}
