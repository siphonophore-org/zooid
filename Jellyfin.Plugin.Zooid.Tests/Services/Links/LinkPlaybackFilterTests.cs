using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// The link playback filter must let a link be read only by a user the source allowed, and keep every link address out of Jellyfin's responses.
/// </summary>
public sealed partial class LinkPlaybackFilterTests
{
    private const string LinkPath = "/media/Film.strm";
    private const string LinkUrl = "http://127.0.0.1:8096/Zooid/Videos/aaaa?k=secret";
    private static readonly Guid User = Guid.Parse("11111111111111111111111111111111");
    private readonly Movie _movie = new() { Id = Guid.NewGuid(), Path = LinkPath };
    private readonly LinkFakeRegistry _registry = new LinkFakeRegistry().Add(new LinkEntry(LinkPath, "/media/Film.mkv", "aaaa", "a"));
    private readonly LinkGrants _grants = new();
    private readonly InterfaceStub _access;
    private readonly ILinkAccess _chooser;
    private readonly ILibraryManager _library;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkPlaybackFilterTests"/> class.
    /// </summary>
    public LinkPlaybackFilterTests()
    {
        (_library, var libraryStub) = InterfaceStub.Create<ILibraryManager>();
        libraryStub.Answer(nameof(ILibraryManager.GetItemById), _ => _movie);
        (_chooser, _access) = InterfaceStub.Create<ILinkAccess>();
        _access.Answer(nameof(ILinkAccess.ChooseAsync), args => Task.FromResult(new LinkChoice(LinkFallback.PrimaryOf((LinkEntry)args[0]!), null)));
    }

    /// <summary>
    /// The filter and its two hooks refuse missing arguments.
    /// True: the mistake is named where it was made.
    /// False: a null would throw inside every Jellyfin request the filter sees.
    /// </summary>
    [Fact]
    public async Task Members_NullArguments_Throw()
    {
        var logger = NullLogger<LinkPlaybackFilter>.Instance;
        var filter = Filter();
        var executing = Executing("MediaInfo", "GetPostedPlaybackInfo", User);
        var result = new ResultExecutingContext(executing, new List<IFilterMetadata>(), new OkResult(), new object());

        Assert.Throws<ArgumentNullException>(() => new LinkPlaybackFilter(null!, _registry, _grants, _chooser, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkPlaybackFilter(_library, null!, _grants, _chooser, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkPlaybackFilter(_library, _registry, null!, _chooser, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkPlaybackFilter(_library, _registry, _grants, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkPlaybackFilter(_library, _registry, _grants, _chooser, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => filter.OnActionExecutionAsync(null!, () => Task.FromResult<ActionExecutedContext>(null!)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => filter.OnActionExecutionAsync(executing, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => filter.OnResultExecutionAsync(null!, () => Task.FromResult<ResultExecutedContext>(null!)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => filter.OnResultExecutionAsync(result, null!));
    }

    /// <summary>
    /// A play request for a link with no user, or the empty user id, is refused and no source is asked.
    /// True: every link play is tied to a known user before a source is asked.
    /// False: an anonymous request would be approved as nobody and grant the link to the next reader.
    /// </summary>
    /// <param name="claim">The user id claim on the request, or null for none.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("not-a-guid")]
    public async Task OnActionExecutionAsync_PlayWithoutAUser_IsRefused(string? claim)
    {
        var context = Executing("MediaInfo", "GetPostedPlaybackInfo", null, claim);

        var ran = await Run(Filter(), context);

        var refused = Assert.IsType<ObjectResult>(context.Result);
        Assert.False(ran);
        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
        Assert.Equal("This item streams from another server, which refused: This server could not tell who is playing.", refused.Value);
        Assert.Empty(_access.Calls);
        Assert.Null(_grants.Use("aaaa"));
    }

    /// <summary>
    /// A request to a controller or action the filter does not watch goes through without a link lookup.
    /// True: the filter costs ordinary requests nothing.
    /// False: every Jellyfin request would look its item up in the link table.
    /// </summary>
    /// <param name="controller">The request's controller.</param>
    /// <param name="action">The request's action.</param>
    [Theory]
    [InlineData("Items", "GetItems")]
    [InlineData("MediaInfo", "GetBitrateTestBytes")]
    [InlineData("Videos", "GetAdditionalPart")]
    [InlineData("Subtitle", "SearchRemoteSubtitles")]
    [InlineData("Library", "GetSimilarItems")]
    public async Task OnActionExecutionAsync_UnwatchedRoute_PassesWithoutALookup(string controller, string action)
    {
        var context = Executing(controller, action, User);

        var ran = await Run(Filter(), context);

        Assert.True(ran);
        Assert.Null(context.Result);
        Assert.Equal(0, _registry.Finds);
    }

    /// <summary>
    /// A granted direct play is streamed by this server only when a streamer is present, the setting allows it, and the request is a static video read.
    /// True: Stream Links Directly decides whether the plugin or Jellyfin serves a direct play.
    /// False: the setting would be ignored, or a transcode request would be answered with the raw file.
    /// </summary>
    /// <param name="hasStreamer">Whether a streamer is present.</param>
    /// <param name="direct">Whether Stream Links Directly is on.</param>
    /// <param name="query">The request's query string.</param>
    /// <param name="streamed">Whether the plugin streams the play.</param>
    [Theory]
    [InlineData(true, true, "?static=true", true)]
    [InlineData(true, true, "?static=TRUE", true)]
    [InlineData(true, true, "?static=false", false)]
    [InlineData(true, true, "", false)]
    [InlineData(true, false, "?static=true", false)]
    [InlineData(false, true, "?static=true", false)]
    public async Task OnActionExecutionAsync_GrantedStream_IsStreamedHereOnlyAsDirectPlay(bool hasStreamer, bool direct, string query, bool streamed)
    {
        _grants.Grant("aaaa", User, new LinkRoute("b", "bbbb"));
        var config = new FakeConfigManager(new PluginConfiguration { StreamLinksDirectly = direct });
        var context = Executing("Videos", "GetVideoStream", User);
        context.HttpContext.Request.QueryString = new QueryString(query);

        var ran = await Run(Filter(hasStreamer ? Streamer() : null, config), context);

        Assert.Equal(!streamed, ran);
        if (streamed)
        {
            var result = Assert.IsType<LinkStreamResult>(context.Result);
            Assert.Equal(new LinkGrant(User, false, new LinkRoute("b", "bbbb")), result.Grant);
        }
        else
        {
            Assert.Null(context.Result);
        }
    }

    /// <summary>
    /// A subtitle or attachment request with no user goes through only while a viewer is playing the link, and nothing else does.
    /// True: a player that sends no token, such as webOS, shows a link's subtitles during a play.
    /// False: either those players get no subtitles, or a link's video or an idle link's subtitles open to anyone.
    /// </summary>
    /// <param name="controller">The request's controller.</param>
    /// <param name="action">The request's action.</param>
    /// <param name="viewer">Whether another user holds a live grant on the link.</param>
    /// <param name="probe">Whether this server's probe holds a grant on the link.</param>
    /// <param name="passes">Whether the request goes through.</param>
    [Theory]
    [InlineData("Subtitle", "GetSubtitle", true, false, true)]
    [InlineData("Subtitle", "GetSubtitleWithTicks", true, false, true)]
    [InlineData("VideoAttachments", "GetAttachment", true, false, true)]
    [InlineData("Subtitle", "GetSubtitle", false, false, false)]
    [InlineData("Subtitle", "GetSubtitle", false, true, false)]
    [InlineData("Videos", "GetVideoStream", true, false, false)]
    [InlineData("DynamicHls", "GetMasterHlsVideoPlaylist", true, false, false)]
    public async Task OnActionExecutionAsync_RequestWithoutAUser_PassesOnlyForSubtitlesDuringAPlay(string controller, string action, bool viewer, bool probe, bool passes)
    {
        if (viewer)
        {
            _grants.Grant("aaaa", User);
        }

        if (probe)
        {
            _grants.GrantProbe("aaaa");
        }

        var context = Executing(controller, action, null);

        var ran = await Run(Filter(), context);

        Assert.Equal(passes, ran);
        Assert.Equal(passes ? null : 403, (context.Result as ObjectResult)?.StatusCode);
    }

    /// <summary>
    /// A stream with no token that names the play session of a signed-in play reads as that user, from the link cache
    /// under Cached only, and also from a source that allows it under Enabled.
    /// True: Kodi and Android play links once compatibility mode allows it on both servers, and a cached file always plays.
    /// False: a player with no token would play a link neither server allowed, or be refused one both allowed.
    /// </summary>
    /// <param name="mode">This server's compatibility mode.</param>
    /// <param name="sourceAllows">Whether the source allows compatibility mode for this server.</param>
    /// <param name="cached">Whether the link's file is in the link cache.</param>
    /// <param name="passes">Whether the stream goes through.</param>
    [Theory]
    [InlineData(LinkCompatibilityMode.Disabled, true, true, false)]
    [InlineData(LinkCompatibilityMode.CachedOnly, true, false, false)]
    [InlineData(LinkCompatibilityMode.CachedOnly, false, true, true)]
    [InlineData(LinkCompatibilityMode.Enabled, true, false, true)]
    [InlineData(LinkCompatibilityMode.Enabled, false, false, false)]
    [InlineData(LinkCompatibilityMode.Enabled, false, true, true)]
    public async Task OnActionExecutionAsync_StreamWithOnlyAPlaySession_FollowsCompatibilityMode(LinkCompatibilityMode mode, bool sourceAllows, bool cached, bool passes)
    {
        var folder = Path.Combine(Path.GetTempPath(), "zooid-filter-compat-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string Id = "0123456789abcdef0123456789abcdef";
            var config = new FakeConfigManager(new PluginConfiguration { LinkCompatibility = mode, LinkCacheSizing = LinkCacheSizing.Fixed, LinkCacheSizeGb = 1 });
            var cache = new LinkCache(config, folder, NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
            if (cached)
            {
                File.WriteAllBytes(cache.PartPathFor(Id, ".mkv"), new byte[100]);
                Assert.True(cache.Complete(Id, ".mkv", 100, CacheReason.Played));
            }

            _access.Answer(nameof(ILinkAccess.AllowsCompatibility), _ => sourceAllows);
            var registry = new LinkFakeRegistry().Add(new LinkEntry(LinkPath, "/media/Film.mkv", Id, "a", 100));
            var filter = new LinkPlaybackFilter(_library, registry, _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, null, config, cache: cache);
            await PressPlay(filter, "play");

            var stream = Executing("Videos", "GetVideoStream", null);
            stream.HttpContext.Request.QueryString = new QueryString("?static=true&PlaySessionId=play");
            var ran = await Run(filter, stream);

            var other = Executing("Videos", "GetVideoStream", null);
            other.HttpContext.Request.QueryString = new QueryString("?static=true&PlaySessionId=guess");
            Assert.False(await Run(filter, other));

            Assert.Equal(passes, ran);
            Assert.Equal(passes ? null : 403, (stream.Result as ObjectResult)?.StatusCode);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>
    /// A signed in user who never pressed play is refused a link's subtitles, even while somebody else is playing it.
    /// True: a named user reads a link only under their own permission.
    /// False: one viewer's play would let every signed in user read the link's subtitles as them.
    /// </summary>
    [Fact]
    public async Task OnActionExecutionAsync_SubtitleForAUserWithoutAGrant_IsRefused()
    {
        _grants.Grant("aaaa", User);
        var context = Executing("Subtitle", "GetSubtitle", Guid.NewGuid());

        var ran = await Run(Filter(), context);

        Assert.False(ran);
        Assert.Equal(403, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    /// <summary>
    /// A page of items loses the address of each link source and keeps every other source as it was.
    /// True: no client ever receives a link's loopback URL and its secret.
    /// False: a library listing would hand every link's secret to any signed in user.
    /// </summary>
    [Fact]
    public async Task OnResultExecutionAsync_PageOfItems_ClearsOnlyLinkAddresses()
    {
        var link = new MediaSourceInfo { Id = "not-a-guid", Path = LinkUrl, Protocol = MediaProtocol.Http, IsRemote = true };
        var users = new MediaSourceInfo { Path = "http://example.invalid/stream", Protocol = MediaProtocol.Http, IsRemote = true };
        var file = new MediaSourceInfo { Path = "/media/Other.mkv", Protocol = MediaProtocol.File };
        var page = new QueryResult<BaseItemDto>(new[]
        {
            new BaseItemDto { MediaSources = new[] { link, users } },
            new BaseItemDto { MediaSources = new[] { file } },
            new BaseItemDto()
        });

        var ran = await RunResult(Filter(), new ObjectResult(page));

        Assert.True(ran);
        Assert.Equal((null, MediaProtocol.File, false), (link.Path, link.Protocol, link.IsRemote));
        Assert.Equal(("http://example.invalid/stream", MediaProtocol.Http, true), (users.Path, users.Protocol, users.IsRemote));
        Assert.Equal("/media/Other.mkv", file.Path);
    }

    /// <summary>
    /// A link's media source carries the size of the file it stands in for, and keeps Jellyfin's when none is recorded.
    /// True: clients show the film's real size, not the few bytes of its .strm.
    /// False: the media info would list a 4K film as a hundred bytes, or a size of 0.
    /// </summary>
    /// <param name="recorded">The size the link table records for the file.</param>
    /// <param name="expected">The size the response carries.</param>
    [Theory]
    [InlineData(734003200L, 734003200L)]
    [InlineData(0L, 111L)]
    public async Task OnResultExecutionAsync_LinkSource_CarriesTheFilesSize(long recorded, long expected)
    {
        var registry = new LinkFakeRegistry().Add(new LinkEntry(LinkPath, "/media/Film.mkv", "aaaa", "a", recorded));
        var source = new MediaSourceInfo { Id = _movie.Id.ToString("N"), Path = LinkUrl, Protocol = MediaProtocol.Http, IsRemote = true, Size = 111 };
        var filter = new LinkPlaybackFilter(_library, registry, _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance);

        await RunResult(filter, new ObjectResult(new PlaybackInfoResponse { MediaSources = new[] { source } }));

        Assert.Equal(expected, source.Size);
        Assert.Null(source.Path);
    }

    /// <summary>
    /// A lazily built list of items is made concrete, so the cleared addresses are the ones written out.
    /// True: the response that leaves the server is the one the filter cleaned.
    /// False: the list would be built again when written, with every link address back in it.
    /// </summary>
    [Fact]
    public async Task OnResultExecutionAsync_LazyList_IsMadeConcreteAndCleared()
    {
        var result = new ObjectResult(Enumerable.Range(0, 2).Select(_ => new BaseItemDto { MediaSources = new[] { new MediaSourceInfo { Path = LinkUrl } } }));

        await RunResult(Filter(), result);

        var items = Assert.IsType<List<BaseItemDto>>(result.Value);
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Null(item.MediaSources[0].Path));
    }

    /// <summary>
    /// A result with no value, or one that is not about items, goes out unchanged.
    /// True: the filter leaves every other Jellyfin response alone.
    /// False: a plain text or empty response would be broken by the filter.
    /// </summary>
    /// <param name="hasValue">Whether the result carries a value.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnResultExecutionAsync_OtherResults_AreUntouched(bool hasValue)
    {
        var result = new ObjectResult(hasValue ? "plain text" : null);

        var ran = await RunResult(Filter(), result);

        Assert.True(ran);
        Assert.Equal(hasValue ? "plain text" : null, result.Value);
    }

    /// <summary>Has the user press play on the film, and Jellyfin answer with a play session.</summary>
    private async Task PressPlay(LinkPlaybackFilter filter, string playSession)
    {
        var play = Executing("MediaInfo", "GetPostedPlaybackInfo", User);
        Assert.True(await Run(filter, play));
        var answer = new ObjectResult(new PlaybackInfoResponse { PlaySessionId = playSession, MediaSources = Array.Empty<MediaSourceInfo>() });
        await filter.OnResultExecutionAsync(new ResultExecutingContext(play, new List<IFilterMetadata>(), answer, new object()), () => Task.FromResult<ResultExecutedContext>(null!));
    }

    private static async Task<bool> Run(LinkPlaybackFilter filter, ActionExecutingContext context)
    {
        var ran = false;
        await filter.OnActionExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });
        return ran;
    }

    /// <summary>
    /// A download of a link the source allows is streamed here as a download of the copy's name, counted as a stream, and only the download question is asked.
    /// True: the Download button saves the film itself, after the source checked download permission, within this server's stream limits.
    /// False: the download would be refused, hand out the .strm, skip the source's download check, or escape the stream limits.
    /// </summary>
    [Fact]
    public async Task OnActionExecutionAsync_DownloadAllowed_IsStreamedAsADownload()
    {
        _access.Answer(nameof(ILinkAccess.ChooseForDownloadAsync), _ => Task.FromResult(new LinkChoice(new LinkRoute("b", "bbbb"), null)));
        var context = Executing("Library", "GetDownload", User);

        var ran = await Run(Filter(Streamer()), context);

        var result = Assert.IsType<LinkStreamResult>(context.Result);
        Assert.False(ran);
        Assert.Equal(new LinkGrant(User, false, new LinkRoute("b", "bbbb"), Download: true), result.Grant);
        Assert.Equal("Film.mkv", DownloadNameOf(result));
        Assert.Equal(nameof(ILinkAccess.ChooseForDownloadAsync), Assert.Single(_access.Calls).Name);
        Assert.Equal(new LinkRoute("b", "bbbb"), _grants.RouteFor("aaaa", User));
    }

    /// <summary>
    /// A download the source refuses ends with 403 and the source's reason.
    /// True: a user the source bars from downloading gets nothing.
    /// False: the file would be sent anyway, or the refusal would carry no reason.
    /// </summary>
    [Fact]
    public async Task OnActionExecutionAsync_DownloadRefused_IsRefusedWithTheReason()
    {
        _access.Answer(nameof(ILinkAccess.ChooseForDownloadAsync), _ => Task.FromResult(new LinkChoice(null, "the account you stream as on the source may not download media")));
        var context = Executing("Library", "GetDownload", User);

        var ran = await Run(Filter(Streamer()), context);

        var refused = Assert.IsType<ObjectResult>(context.Result);
        Assert.False(ran);
        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
        Assert.Equal("This item streams from another server, which refused: the account you stream as on the source may not download media", refused.Value);
    }

    /// <summary>
    /// A download of a cached link is sent without asking the source.
    /// True: a cached file is this server's own, and downloads under this server's rules as it plays.
    /// False: a cached file would fail to download while its source is down or refuses.
    /// </summary>
    [Fact]
    public async Task OnActionExecutionAsync_DownloadOfACachedLink_DoesNotAskTheSource()
    {
        var folder = Path.Combine(Path.GetTempPath(), "zooid-filter-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string Cached = "0123456789abcdef0123456789abcdef";
            var cache = new LinkCache(new FakeConfigManager(new PluginConfiguration { LinkCacheSizing = Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration.LinkCacheSizing.Fixed, LinkCacheSizeGb = 1 }), folder, NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
            File.WriteAllBytes(cache.PartPathFor(Cached, ".mkv"), new byte[100]);
            Assert.True(cache.Complete(Cached, ".mkv", 100, CacheReason.Played));
            var registry = new LinkFakeRegistry().Add(new LinkEntry(LinkPath, "/media/Film.mkv", Cached, "a", 100));
            var filter = new LinkPlaybackFilter(_library, registry, _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, Streamer(), cache: cache);
            var context = Executing("Library", "GetDownload", User);

            var ran = await Run(filter, context);

            var result = Assert.IsType<LinkStreamResult>(context.Result);
            Assert.False(ran);
            Assert.True(result.Grant.Download);
            Assert.Equal("Film.mkv", DownloadNameOf(result));
            Assert.Empty(_access.Calls);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A download with no user is refused without asking the source.
    /// True: every download is tied to a user before a source is asked.
    /// False: an anonymous request would be checked as nobody.
    /// </summary>
    [Fact]
    public async Task OnActionExecutionAsync_DownloadWithoutAUser_IsRefused()
    {
        var context = Executing("Library", "GetDownload", null);

        var ran = await Run(Filter(Streamer()), context);

        Assert.False(ran);
        Assert.Equal("This item streams from another server, which refused: This server could not tell who is downloading.", Assert.IsType<ObjectResult>(context.Result).Value);
        Assert.Empty(_access.Calls);
    }

    /// <summary>
    /// Jellyfin's file route still refuses a link, even with a streamer to send the file.
    /// True: only the download route, which checks download permission, sends a link's file.
    /// False: any user who can see the item could save it without download permission.
    /// </summary>
    [Fact]
    public async Task OnActionExecutionAsync_FileRoute_StillRefusesALink()
    {
        var context = Executing("Library", "GetFile", User);

        var ran = await Run(Filter(Streamer()), context);

        Assert.False(ran);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
        Assert.Empty(_access.Calls);
    }

    /// <summary>
    /// A song link plays from the stream and file routes with no playback request first, by asking the source then.
    /// True: a music player that goes straight to a song's file gets the song.
    /// False: it would be told to press play again, or be sent the .strm and its secret.
    /// </summary>
    /// <param name="controller">The request's controller.</param>
    /// <param name="action">The request's action.</param>
    /// <param name="allowed">Whether the source allows the play.</param>
    [Theory]
    [InlineData("Audio", "GetAudioStream", true)]
    [InlineData("Audio", "GetAudioStream", false)]
    [InlineData("Library", "GetFile", true)]
    [InlineData("Library", "GetFile", false)]
    public async Task OnActionExecutionAsync_SongAskedForDirectly_AsksTheSource(string controller, string action, bool allowed)
    {
        if (!allowed)
        {
            _access.Answer(nameof(ILinkAccess.ChooseAsync), _ => Task.FromResult(new LinkChoice(null, "no")));
        }

        var filter = SongFilter(new Audio { Id = _movie.Id, Path = SongPath });
        var context = Executing(controller, action, User);
        context.HttpContext.Request.QueryString = new QueryString("?static=true");

        var ran = await Run(filter, context);

        Assert.False(ran);
        Assert.Single(_access.Calls);
        if (allowed)
        {
            Assert.Equal(User, Assert.IsType<LinkStreamResult>(context.Result).Grant.UserId);
        }
        else
        {
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
        }
    }

    /// <summary>
    /// An audiobook's .strm is refused on every route that could stream it.
    /// True: a link's secret never reaches a player.
    /// False: the player would receive the .strm's text.
    /// </summary>
    /// <param name="controller">The request's controller.</param>
    /// <param name="action">The request's action.</param>
    [Theory]
    [InlineData("Audio", "GetAudioStream")]
    [InlineData("UniversalAudio", "GetUniversalAudioStream")]
    [InlineData("Videos", "GetVideoStream")]
    [InlineData("MediaInfo", "GetPostedPlaybackInfo")]
    [InlineData("Library", "GetFile")]
    public async Task OnActionExecutionAsync_Audiobook_IsRefused(string controller, string action)
    {
        _grants.Grant("aaaa", User);
        var context = Executing(controller, action, User);

        var ran = await Run(SongFilter(new MediaBrowser.Controller.Entities.AudioBook { Id = _movie.Id, Path = SongPath }), context);

        Assert.False(ran);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
        Assert.Empty(_access.Calls);
    }

    /// <summary>
    /// Every request Jellyfin goes on to answer for a song names the source that holds its address, whatever the player named.
    /// True: Jellyfin streams and transcodes the song itself.
    /// False: Jellyfin would read the .strm, and send its text and secret to the player.
    /// </summary>
    /// <param name="controller">The request's controller.</param>
    /// <param name="action">The request's action.</param>
    [Theory]
    [InlineData("UniversalAudio", "GetUniversalAudioStream")]
    [InlineData("MediaInfo", "GetPostedPlaybackInfo")]
    [InlineData("Audio", "GetAudioStream")]
    [InlineData("Videos", "GetVideoStream")]
    [InlineData("DynamicHls", "GetHlsAudioSegment")]
    public async Task OnActionExecutionAsync_Song_NamesTheSourceWithItsAddress(string controller, string action)
    {
        _grants.Grant("aaaa", User);
        var context = Executing(controller, action, User);
        context.ActionArguments["mediaSourceId"] = _movie.Id.ToString("N");

        var ran = await Run(SongFilter(new Audio { Id = _movie.Id, Path = SongPath }), context);

        Assert.True(ran);
        Assert.Equal(LinkSongSource.IdFor(_movie.Id), context.ActionArguments["mediaSourceId"]);
    }

    /// <summary>
    /// A song's .strm that holds a link's address but has no row is refused, and one that holds another address is not touched.
    /// True: a link whose row is gone cannot be read for its secret, and a user's own .strm is left to Jellyfin.
    /// False: Jellyfin would send the leftover .strm as it is.
    /// </summary>
    /// <param name="url">The address in the .strm.</param>
    /// <param name="controller">The request's controller.</param>
    /// <param name="passes">Whether the request goes through.</param>
    [Theory]
    [InlineData("http://127.0.0.1:8096/Zooid/Audio/aaaa?k=s", "Audio", false)]
    [InlineData("http://127.0.0.1:8096/Zooid/Audio/aaaa?k=s", "Videos", false)]
    [InlineData("http://radio.example.com/live", "Audio", true)]
    public async Task OnActionExecutionAsync_SongLinkWithNoRow_IsRefused(string url, string controller, bool passes)
    {
        var path = Path.Combine(Path.GetTempPath(), "zooid-song-" + Guid.NewGuid().ToString("N") + ".strm");
        File.WriteAllText(path, url);
        try
        {
            var (library, stub) = InterfaceStub.Create<ILibraryManager>();
            stub.Answer(nameof(ILibraryManager.GetItemById), _ => new Audio { Id = _movie.Id, Path = path });
            var filter = new LinkPlaybackFilter(library, new LinkFakeRegistry(), _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, Streamer());

            var ran = await Run(filter, Executing(controller, controller == "Audio" ? "GetAudioStream" : "GetVideoStream", User));

            Assert.Equal(passes, ran);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A song's playback answer offers one source, under the item's own ID and with no address.
    /// True: the player plays the song and never sees the .strm or the link's secret.
    /// False: the player could pick the .strm, or read the secret from the address.
    /// </summary>
    [Fact]
    public async Task OnResultExecutionAsync_SongPlayback_OffersOnlyTheSong()
    {
        var own = new MediaSourceInfo { Id = _movie.Id.ToString("N"), Path = SongPath };
        var song = new MediaSourceInfo { Id = LinkSongSource.IdFor(_movie.Id), Path = "http://127.0.0.1:8096/Zooid/Audio/aaaa?k=s", Protocol = MediaProtocol.Http, IsRemote = true };
        var response = new PlaybackInfoResponse { MediaSources = new[] { own, song } };

        await RunResult(SongFilter(new Audio { Id = _movie.Id, Path = SongPath }), new ObjectResult(response));

        var left = Assert.Single(response.MediaSources);
        Assert.Same(song, left);
        Assert.Equal((_movie.Id.ToString("N"), null, 100L), (left.Id, left.Path, left.Size));
    }

    /// <summary>
    /// A song asked for with no user is refused and no source is asked.
    /// True: every play of a song belongs to a known user.
    /// False: anyone could stream a linked song by its item ID.
    /// </summary>
    /// <param name="controller">The request's controller.</param>
    /// <param name="action">The request's action.</param>
    [Theory]
    [InlineData("Audio", "GetAudioStream")]
    [InlineData("Library", "GetFile")]
    public async Task OnActionExecutionAsync_SongWithoutAUser_IsRefused(string controller, string action)
    {
        var context = Executing(controller, action, null);

        var ran = await Run(SongFilter(new Audio { Id = _movie.Id, Path = SongPath }), context);

        Assert.False(ran);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
        Assert.Empty(_access.Calls);
    }

    private const string SongPath = "/media/01 Song.strm";

    private LinkPlaybackFilter SongFilter(MediaBrowser.Controller.Entities.BaseItem item)
    {
        var (library, stub) = InterfaceStub.Create<ILibraryManager>();
        stub.Answer(nameof(ILibraryManager.GetItemById), _ => item);
        var registry = new LinkFakeRegistry().Add(new LinkEntry(SongPath, "/media/01 Song.flac", "aaaa", "a", 100));
        return new LinkPlaybackFilter(library, registry, _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, Streamer());
    }

    private async Task<bool> RunResult(LinkPlaybackFilter filter, ObjectResult result)
    {
        var context = new ResultExecutingContext(Executing("Items", "GetItems", User), new List<IFilterMetadata>(), result, new object());
        var ran = false;
        await filter.OnResultExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult<ResultExecutedContext>(null!);
        });
        return ran;
    }

    private ActionExecutingContext Executing(string controller, string action, Guid? user, string? rawClaim = null)
    {
        var route = new RouteData();
        route.Values["itemId"] = _movie.Id.ToString("N");
        var http = new DefaultHttpContext();
        var claim = rawClaim ?? user?.ToString();
        if (claim is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("Jellyfin-UserId", claim) }, "test"));
        }

        var context = new ActionContext(http, route, new ControllerActionDescriptor { ControllerName = controller, ActionName = action });
        return new ActionExecutingContext(context, new List<IFilterMetadata>(), new Dictionary<string, object?>(), new object());
    }

    private LinkPlaybackFilter Filter(LinkStreamer? streamer = null, IPluginConfigurationManager? config = null)
        => new(_library, _registry, _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, streamer, config);

    /// <summary>Reads the file name a result saves a download as, which only its stream uses.</summary>
    private static string? DownloadNameOf(LinkStreamResult result)
        => (string?)typeof(LinkStreamResult).GetField("_downloadName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(result);

    private LinkStreamer Streamer()
    {
        var host = TestIdentity.Create();
        return new LinkStreamer(new FakeConfigManager(), new FakeClientFactory(), _chooser, _grants, new LinkHealth(), NullLogger<LinkStreamer>.Instance, Timeout.InfiniteTimeSpan);
    }
}
