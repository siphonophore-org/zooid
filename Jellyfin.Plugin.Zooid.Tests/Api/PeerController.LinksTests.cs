using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The routes behind links hand this server's files and their facts only to a proven server that may link here, and only for what the caller may see.
/// </summary>
[Collection(MediaSourcesCollection.Name)]
public sealed class PeerControllerLinksTests : IDisposable
{
    private const string PeerId = ControllerTestHarness.PeerId;
    private const string Gone = "The file is gone from the source.";
    private static readonly Guid ItemId = Guid.Parse("11111111111111111111111111111111");
    private static readonly Guid Library = Guid.Parse("44444444444444444444444444444444");
    private static readonly Guid Scoped = Guid.Parse("22222222222222222222222222222222");

    private readonly ControllerTestHarness _harness = new();
    private readonly LinkSessions _sessions = new();
    private readonly ISessionManager _sessionManager;
    private readonly IMediaSourceManager _mediaSources;
    private readonly IChapterManager _chapters;
    private readonly InterfaceStub _chaptersStub;
    private readonly ITrickplayManager _trickplay;
    private readonly SourceServer _peer;
    private readonly string _file;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeerControllerLinksTests"/> class, with a paired Sync peer that may link and one film on disk.
    /// </summary>
    public PeerControllerLinksTests()
    {
        _peer = _harness.AddPeer(ServerMode.Sync);
        _peer.AllowLinking = true;
        _peer.OfferedLibraryIds.Add(Library.ToString("N"));
        _file = Path.Combine(_harness.TempDir, "Film.mkv");
        File.WriteAllBytes(_file, new byte[1234]);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), args => args[0] is Guid id && id == ItemId ? new Movie { Id = ItemId, Path = _file, RunTimeTicks = 99 } : null);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetCollectionFolders), _ => new List<Folder> { new() { Id = Library } });
        _harness.LibraryStub.Answer(nameof(ILibraryManager.FindByPath), args => args[0] is string path && path.StartsWith("/m/", StringComparison.Ordinal) ? new Movie { Id = Guid.NewGuid(), Path = path } : null);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetVirtualFolders), _ => new List<VirtualFolderInfo> { new() { ItemId = Library.ToString("N"), Locations = new[] { "/m" } } });

        (_sessionManager, var sessionStub) = InterfaceStub.Create<ISessionManager>();
        sessionStub.Answer("get_Sessions", _ => Array.Empty<SessionInfo>());
        (_mediaSources, var mediaStub) = InterfaceStub.Create<IMediaSourceManager>();
        mediaStub.Answer(nameof(IMediaSourceManager.GetMediaStreams), _ => new List<MediaStream>());
        mediaStub.Answer(nameof(IMediaSourceManager.GetMediaAttachments), _ => new List<MediaAttachment>());
        (_chapters, _chaptersStub) = InterfaceStub.Create<IChapterManager>();
        _chaptersStub.Answer(nameof(IChapterManager.GetChapters), _ => new List<ChapterInfo>());
        (_trickplay, var trickplayStub) = InterfaceStub.Create<ITrickplayManager>();
        trickplayStub.Answer(nameof(ITrickplayManager.GetTrickplayResolutions), _ => Task.FromResult(new Dictionary<int, Jellyfin.Database.Implementations.Entities.TrickplayInfo>()));
    }

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// Every link route refuses a request that no connection here signed, before it reads anything, whatever server it names.
    /// True: no file, file fact, or session reaches a caller that only claims to be a listed server.
    /// False: a caller could stream this server's files by naming a listed server's ID.
    /// </summary>
    [Theory]
    [InlineData("ffffffffffffffffffffffffffffffff")]
    [InlineData(null)]
    public async Task SenderRoutes_UnsignedOrUnknownSigner_AreRefused(string? signedBy)
    {
        const int status = StatusCodes.Status403Forbidden;
        var controller = _harness.PeerRoutes(signedBy);
        var policy = Policy();

        var answers = new[]
        {
            controller.Stream(ItemId, null, probe: true, fill: false, policy, _sessions),
            controller.CheckStream(new LinkStreamCheckRequest { ItemId = ItemId.ToString("N"), Probe = true }, policy, _harness.Library).Result!,
            await controller.Playback(new PeerPlaybackReport { ItemId = ItemId.ToString("N"), SessionKey = "s" }, PlaybackSessions()),
            (await controller.DescribeLinks(new PeerLinkDescribeRequest { ItemIds = { ItemId.ToString("N") } }, _harness.Library, _harness.UserManager, _mediaSources, _chapters, _trickplay)).Result!,
            await controller.LinkImage(ItemId, "Chapter", 0, 0, _harness.Library, _harness.UserManager, _chapters, _trickplay)
        };

        Assert.All(answers, answer => Assert.Equal(status, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(answer).StatusCode));
    }

    /// <summary>
    /// A proven server whose entry does not allow linking is refused its stream, its link facts, and its link images with 403.
    /// True: linking is off until the operator switches it on for that entry.
    /// False: any paired server could stream files without the operator's leave.
    /// </summary>
    [Theory]
    [InlineData(false, ServerMode.Sync)]
    [InlineData(true, ServerMode.Pull)]
    public async Task LinkRoutes_LinkingNotAllowedForTheEntry_Answer403(bool allowLinking, ServerMode mode)
    {
        (_peer.AllowLinking, _peer.Mode) = (allowLinking, mode);
        var controller = _harness.PeerRoutes();

        var stream = controller.Stream(ItemId, null, probe: true, fill: false, Policy(), _sessions);
        var described = await controller.DescribeLinks(new PeerLinkDescribeRequest { ItemIds = { ItemId.ToString("N") } }, _harness.Library, _harness.UserManager, _mediaSources, _chapters, _trickplay);
        var image = await controller.LinkImage(ItemId, "Chapter", 0, 0, _harness.Library, _harness.UserManager, _chapters, _trickplay);
        var check = controller.CheckStream(new LinkStreamCheckRequest { ItemId = ItemId.ToString("N"), Probe = true }, Policy(), _harness.Library);

        Assert.All(new[] { stream, described.Result!, image }, answer =>
        {
            var refused = Assert.IsType<ObjectResult>(answer);
            Assert.Equal((StatusCodes.Status403Forbidden, "Linking is not allowed for Peer here."), (refused.StatusCode, ReasonText.English(refused.Value as string)));
        });
        var checkedBody = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(check.Result).Value);
        Assert.Equal((false, "Linking is not allowed for Peer here."), (checkedBody.Allowed, ReasonText.English(checkedBody.Reason)));
    }

    /// <summary>
    /// A probe of a file this server holds is answered with the file, with range support.
    /// True: the linking server can read media info from the start or the end of the file.
    /// False: a link would never get its runtime or streams, or a probe would have to read the whole file.
    /// </summary>
    [Fact]
    public void Stream_ProbeOfAFileHere_AnswersTheFileWithRanges()
    {
        var result = _harness.PeerRoutes().Stream(ItemId, null, probe: true, fill: false, Policy(), _sessions);

        var file = Assert.IsType<FileStreamResult>(result);
        using (file.FileStream)
        {
            Assert.True(file.EnableRangeProcessing);
            Assert.Equal(1234, file.FileStream.Length);
            Assert.Equal("video/x-matroska", file.ContentType);
            Assert.NotNull(file.LastModified);
        }
    }

    /// <summary>
    /// A stream is refused with 403 and the reason when the file is gone, is itself a link, or names no viewer.
    /// True: the linking server hears why, and can fall back or tell its viewer.
    /// False: a missing file would surface as a server error, or a stream would start uncounted.
    /// </summary>
    [Theory]
    [InlineData("missing-item", true, Gone)]
    [InlineData("file-deleted", true, Gone)]
    [InlineData("is-a-link", true, "The item is a link on the source, not a file.")]
    [InlineData("here", false, "The request names no viewer.")]
    public void Stream_FileGoneLinkOrNoUser_Answers403WithTheReason(string scenario, bool probe, string reason)
    {
        var itemId = scenario == "missing-item" ? Guid.NewGuid() : ItemId;
        Arrange(scenario);

        var result = _harness.PeerRoutes().Stream(itemId, null, probe, fill: false, Policy(), _sessions);

        var refused = Assert.IsType<ObjectResult>(result);
        Assert.Equal((StatusCodes.Status403Forbidden, reason), (refused.StatusCode, ReasonText.English(refused.Value as string)));
    }

    /// <summary>
    /// A connection whose Plays as user is gone cannot probe a file.
    /// True: a connection reads only what its Plays as user can see, and nothing once that user is removed.
    /// False: a connection could probe every offered file whatever its Plays as user may see.
    /// </summary>
    [Fact]
    public void Stream_PlaysAsUserGone_IsRefused()
    {
        var result = ScopedRoutes().Stream(ItemId, null, probe: true, fill: false, Policy(), _sessions);

        var refused = Assert.IsType<ObjectResult>(result);
        Assert.Equal((StatusCodes.Status403Forbidden, "The account you play as on the source is missing or turned off."), (refused.StatusCode, ReasonText.English(refused.Value as string)));
    }

    /// <summary>
    /// A HEAD is answered and takes no stream, so it neither counts against the limits nor shows as a stream.
    /// True: asking about a file never uses up a stream or counts as one.
    /// False: a player's HEAD would count as a play and hold a stream it never reads.
    /// </summary>
    [Fact]
    public void Stream_Head_TakesNoStream()
    {
        var controller = _harness.PeerRoutes();
        controller.ControllerContext.HttpContext.Request.Method = HttpMethods.Head;

        var result = controller.Stream(ItemId, "viewer-1", probe: false, fill: false, Policy(), _sessions);

        Assert.IsType<PhysicalFileResult>(result);
        Assert.False(_sessions.IsActive(_peer.Key, "viewer-1", ItemId));
    }

    /// <summary>
    /// Cache downloads to one server run at most two at once, and a third is answered 429.
    /// True: uncounted cache downloads cannot take all of this server's upload.
    /// False: a linking server could open any number of full file downloads at once.
    /// </summary>
    [Fact]
    public void Stream_CacheDownloads_AreHeldToTwoAtOnce()
    {
        IActionResult Fill() => _harness.PeerRoutes().Stream(ItemId, null, probe: true, fill: true, Policy(), _sessions);

        var first = Fill();
        var second = Fill();
        var third = Fill();

        Assert.Equal(_file, Assert.IsType<PhysicalFileResult>(first).FileName);
        Assert.True(Assert.IsType<PhysicalFileResult>(second).EnableRangeProcessing);
        Assert.Equal(StatusCodes.Status429TooManyRequests, Assert.IsType<ObjectResult>(third).StatusCode);
    }

    /// <summary>
    /// A stream check without a body, an ID or a path, or with a malformed ID or an overlong path, is refused with 400.
    /// True: a malformed check reaches neither the sender check nor the library.
    /// False: a malformed check would be answered as if it named a file.
    /// </summary>
    [Theory]
    [InlineData("no-body")]
    [InlineData("neither")]
    [InlineData("bad-id")]
    [InlineData("blank-path")]
    [InlineData("path-too-long")]
    public void CheckStream_MalformedRequest_Answers400(string scenario)
    {
        var request = scenario switch
        {
            "no-body" => null,
            "neither" => new LinkStreamCheckRequest(),
            "bad-id" => new LinkStreamCheckRequest { ItemId = "not-an-id", Path = "/m/Film.mkv" },
            "blank-path" => new LinkStreamCheckRequest { ItemId = string.Empty, Path = "  " },
            _ => new LinkStreamCheckRequest { ItemId = ItemId.ToString("N"), Path = new string('a', 4097) }
        };

        var result = _harness.PeerRoutes().CheckStream(request!, Policy(), _harness.Library);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    /// <summary>
    /// An allowed check answers with the item's ID, the file's size, the streams in use, and the stream limit, never below zero.
    /// True: the linking server knows the file is there, how large it is, and how much room the source has.
    /// False: a link would be written without a size, or a negative limit would read as a real one.
    /// </summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(-5, 0)]
    public void CheckStream_Allowed_AnswersTheItemItsSizeAndTheLimit(int maxStreams, int expectedLimit)
    {
        _peer.LinkMaxStreams = maxStreams;
        using var open = _sessions.Open(_peer.Key, "someone", Guid.NewGuid());

        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { ItemId = ItemId.ToString("D"), Probe = true }, Policy(), _harness.Library, _sessions);

        var body = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((true, ItemId.ToString("N"), 1234L, 1, expectedLimit), (body.Allowed, body.ItemId, body.Size, body.StreamsInUse, body.StreamLimit));
    }

    /// <summary>
    /// Every check answer carries how this server rates the caller as a reader, allowed or not.
    /// True: the linking server can prefer the servers that rate it higher.
    /// False: a server rated None here would keep being picked first for plays.
    /// </summary>
    /// <param name="rating">How this server rates the caller.</param>
    /// <param name="itemId">The item the check names.</param>
    [Theory]
    [InlineData(ReaderRating.None, "11111111111111111111111111111111")]
    [InlineData(ReaderRating.High, "11111111111111111111111111111111")]
    [InlineData(ReaderRating.Low, "99999999999999999999999999999999")]
    public void CheckStream_AnswersTheReaderRating(ReaderRating rating, string itemId)
    {
        _peer.ReaderRating = rating;

        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { ItemId = itemId, Probe = true }, Policy(), _harness.Library);

        Assert.Equal(rating, Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).ReaderRating);
    }

    /// <summary>
    /// A check says it checked a download only when one was asked for and allowed.
    /// True: the linking server can tell this server checked download permission.
    /// False: a play would read as a checked download, or a refused download as allowed.
    /// </summary>
    /// <param name="download">Whether the check asks about a download.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckStream_Download_IsSaidToBeChecked(bool download)
    {
        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { ItemId = ItemId.ToString("N"), Probe = true, Download = download }, Policy(), _harness.Library);

        var body = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((!download, false), (body.Allowed, body.DownloadAllowed));
    }

    /// <summary>
    /// An allowed check carries the caller's compatibility mode, and a refusal never allows it.
    /// True: the linking server streams to players with no token only where this server allowed it.
    /// False: a linking server would stream to players with no token that this server never allowed, or never could.
    /// </summary>
    /// <param name="compatibility">Whether the connection allows compatibility mode.</param>
    /// <param name="allowLinking">Whether the connection allows linking.</param>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CheckStream_CarriesCompatibilityModeOnlyWhenAllowed(bool compatibility, bool allowLinking)
    {
        (_peer.LinkCompatibility, _peer.AllowLinking) = (compatibility, allowLinking);

        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { ItemId = ItemId.ToString("N"), Probe = true }, Policy(), _harness.Library);

        var body = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((allowLinking, compatibility && allowLinking), (body.Allowed, body.Compatibility));
    }

    /// <summary>
    /// A check by path finds the file this server holds at that path, and says so when it holds none.
    /// True: a linking server can find the same film here to fall back to.
    /// False: fallback would never find a file, or would be told one exists when it does not.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheckStream_ByPath_FindsTheFileOrSaysItIsNotHere(bool held)
    {
        _harness.LibraryStub.Answer(nameof(ILibraryManager.FindByPath), _ => held ? new Movie { Id = ItemId, Path = _file } : null);

        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { Path = "/media/Film.mkv", Probe = true }, Policy(), _harness.Library);

        var body = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((held, held ? null : "The file is not on this server.", held ? ItemId.ToString("N") : null), (body.Allowed, ReasonText.English(body.Reason), body.ItemId));
        Assert.Equal(0, body.StreamsInUse);
    }

    /// <summary>
    /// A playback report without a body, or with an overlong session key, client type, or viewer ID, is refused with 400.
    /// True: a malformed report creates no session here.
    /// False: an oversized name would be shown on this server's dashboard.
    /// </summary>
    [Theory]
    [InlineData("no-body")]
    [InlineData("session-key")]
    [InlineData("client-type")]
    [InlineData("viewer-id")]
    public async Task Playback_MalformedReport_Answers400(string scenario)
    {
        var tooLong = new string('a', 257);
        var report = scenario switch
        {
            "no-body" => null,
            "session-key" => new PeerPlaybackReport { SessionKey = tooLong },
            "client-type" => new PeerPlaybackReport { SessionKey = "s", ClientType = tooLong },
            _ => new PeerPlaybackReport { SessionKey = "s", ViewerId = tooLong }
        };

        var result = await _harness.PeerRoutes().Playback(report!, PlaybackSessions());

        Assert.IsType<BadRequestObjectResult>(result);
    }

    /// <summary>
    /// A playback report is refused with 403 and the reason when it names no item here, or the connection's Plays as user is gone.
    /// True: a report can only show a session for an item this server has, under a user it still has.
    /// False: a report could move played state for an account that no longer exists.
    /// </summary>
    [Theory]
    [InlineData(false, "not-an-id", "No such item here.")]
    [InlineData(false, "99999999999999999999999999999999", "No such item here.")]
    [InlineData(true, "11111111111111111111111111111111", "The Plays as user for that server is missing here.")]
    public async Task Playback_UnknownItemOrPlaysAsGone_Answers403WithTheReason(bool scoped, string itemId, string reason)
    {
        var report = new PeerPlaybackReport { ItemId = itemId, SessionKey = "s", ViewerId = "viewer-1" };

        var result = await (scoped ? ScopedRoutes() : _harness.PeerRoutes()).Playback(report, PlaybackSessions());

        var refused = Assert.IsType<ObjectResult>(result);
        Assert.Equal((StatusCodes.Status403Forbidden, reason), (refused.StatusCode, ReasonText.English(refused.Value as string)));
    }

    /// <summary>
    /// A describe request without a body or a list, or naming more than 200 items, is refused with 400, and 200 is taken.
    /// True: the batch limit holds at its edge.
    /// False: one request could make this server stat any number of files.
    /// </summary>
    [Theory]
    [InlineData(-1, false)]
    [InlineData(PeerLinkDescribeRequest.MaxItems, true)]
    [InlineData(PeerLinkDescribeRequest.MaxItems + 1, false)]
    public async Task DescribeLinks_BatchSize_IsHeldTo200(int count, bool taken)
    {
        var request = count < 0 ? new PeerLinkDescribeRequest { ItemIds = null! } : new PeerLinkDescribeRequest { ItemIds = Enumerable.Range(0, count).Select(_ => "x").ToList() };

        var result = await Describe(request);
        var none = await Describe(null!);

        Assert.Equal(taken, result.Result is OkObjectResult);
        Assert.Equal(!taken, result.Result is BadRequestObjectResult);
        Assert.IsType<BadRequestObjectResult>(none.Result);
    }

    /// <summary>
    /// Each item is answered in order, with its size when the file is here and the reason when it is not.
    /// True: the linking server keeps links whose file is here and removes the rest, each for its own reason.
    /// False: a link to a removed file would be kept, or a live one removed.
    /// </summary>
    [Fact]
    public async Task DescribeLinks_MixedItems_AnswersEachInOrder()
    {
        var folder = Guid.NewGuid();
        var link = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), args => (Guid)args[0]! switch
        {
            var id when id == ItemId => new Movie { Id = ItemId, Path = _file },
            var id when id == folder => new Folder { Id = folder, Path = _harness.TempDir },
            var id when id == link => new Movie { Id = link, Path = "/m/Other.strm" },
            var id when id == deleted => new Movie { Id = deleted, Path = Path.Combine(_harness.TempDir, "Deleted.mkv") },
            _ => null
        });
        var ids = new List<string> { ItemId.ToString("N"), "not-an-id", Guid.NewGuid().ToString("N"), folder.ToString("N"), link.ToString("N"), deleted.ToString("N") };

        var result = await Describe(new PeerLinkDescribeRequest { ItemIds = ids });

        var items = Assert.IsType<PeerLinkDescribeResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Items;
        Assert.Equal(ids, items.Select(i => i.ItemId));
        Assert.Equal((true, 1234L, null, false), (items[0].Exists, items[0].Size, items[0].Reason, items[0].HasDetails));
        Assert.Equal(new string?[] { Gone, Gone, Gone, "The item is a link on the source, not a file.", Gone }, items.Skip(1).Select(i => ReasonText.English(i.Reason)).ToArray());
        Assert.All(items.Skip(1), i => Assert.False(i.Exists));
    }

    /// <summary>
    /// Details are sent only when asked for, and carry the item's media info.
    /// True: a new link gets its runtime and streams, and a routine check stays light.
    /// False: every check would read media info, or a new link would show no runtime.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DescribeLinks_Details_AreSentOnlyWhenAsked(bool details)
    {
        var result = await Describe(new PeerLinkDescribeRequest { ItemIds = { ItemId.ToString("N") }, Details = details });

        var item = Assert.Single(Assert.IsType<PeerLinkDescribeResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Items);
        Assert.Equal((true, details, details ? 99L : (long?)null), (item.Exists, item.HasDetails, item.RunTimeTicks));
        Assert.Empty(item.Streams);
        Assert.Empty(item.Chapters);
        Assert.Empty(item.Trickplay);
    }

    /// <summary>
    /// A standard user's key whose user is gone is told every file is gone, and reads no image.
    /// True: a scoped key learns nothing about files its user cannot see.
    /// False: a standard user's key could list sizes and images for the whole library.
    /// </summary>
    [Fact]
    public async Task DescribeLinksAndLinkImage_ScopedCallerWhoseUserIsGone_ReadNothing()
    {
        var controller = ScopedRoutes();
        ChapterImage();

        var described = await controller.DescribeLinks(new PeerLinkDescribeRequest { ItemIds = { ItemId.ToString("N") } }, _harness.Library, _harness.UserManager, _mediaSources, _chapters, _trickplay);
        var image = await controller.LinkImage(ItemId, "Chapter", 0, 0, _harness.Library, _harness.UserManager, _chapters, _trickplay);

        var item = Assert.Single(Assert.IsType<PeerLinkDescribeResponse>(Assert.IsType<OkObjectResult>(described.Result).Value).Items);
        Assert.Equal((false, Gone), (item.Exists, ReasonText.English(item.Reason)));
        Assert.IsType<NotFoundResult>(image);
    }

    /// <summary>
    /// A chapter image this server made is sent as a JPEG.
    /// True: a link shows chapter images Jellyfin never makes for it.
    /// False: links would have no chapter images.
    /// </summary>
    [Fact]
    public async Task LinkImage_ChapterImageHere_IsSent()
    {
        var path = ChapterImage();

        var result = await _harness.PeerRoutes().LinkImage(ItemId, "chapter", 0, 0, _harness.Library, _harness.UserManager, _chapters, _trickplay);

        var file = Assert.IsType<PhysicalFileResult>(result);
        Assert.Equal((path, "image/jpeg"), (file.FileName, file.ContentType));
    }

    /// <summary>
    /// An image is answered 404 for an unknown item, a negative or unused index, an unknown kind, a link, or a file that is gone.
    /// True: only an image that exists for a real file here is ever sent.
    /// False: a bad index would throw, or a link's borrowed image would be handed on.
    /// </summary>
    [Theory]
    [InlineData("unknown-item", "Chapter", 0)]
    [InlineData("here", "Chapter", -1)]
    [InlineData("here", "Chapter", 5)]
    [InlineData("here", "Poster", 0)]
    [InlineData("here", "", 0)]
    [InlineData("is-a-link", "Chapter", 0)]
    [InlineData("image-deleted", "Chapter", 0)]
    public async Task LinkImage_NothingToSend_Answers404(string scenario, string kind, int index)
    {
        var image = ChapterImage();
        Arrange(scenario);
        if (scenario == "image-deleted")
        {
            File.Delete(image);
        }

        var result = await _harness.PeerRoutes().LinkImage(scenario == "unknown-item" ? Guid.NewGuid() : ItemId, kind, index, 0, _harness.Library, _harness.UserManager, _chapters, _trickplay);

        Assert.IsType<NotFoundResult>(result);
    }

    /// <summary>
    /// This server's links are listed with the path each copy would have, and its copies are not.
    /// True: a peer matches a link here by the file it stands in for.
    /// False: a peer would read a link here as a real file and link to a link.
    /// </summary>
    [Fact]
    public void Links_LinksAndCopies_ListsOnlyLinksWithTheirCopiedPath()
    {
        _harness.AddContent("link", change: r => (r.StorageMode, r.LocalPath, r.SourcePath) = (StorageMode.Link, "/m/Film/Film.strm", "/src/Film/Film.mkv"));
        _harness.AddContent("promoting", change: r => (r.StorageMode, r.LocalPath, r.SourcePath) = (StorageMode.Promoting, "/m/Show/Ep.strm", "/src/Show/Ep.mp4"));
        _harness.AddContent("copy", change: r => r.LocalPath = "/m/Copy/Copy.mkv");

        var result = _harness.PeerRoutes().Links(_harness.Content, _harness.UserManager, _harness.Library);

        var links = Assert.IsType<PeerLinksResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Links;
        Assert.Equal(
            new[] { ("/m/Film/Film.strm", "/m/Film/Film.mkv"), ("/m/Show/Ep.strm", "/m/Show/Ep.mp4") },
            links.Select(l => (l.LinkPath, l.CopiedPath)).OrderBy(l => l.LinkPath, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// This server's copies from other servers are listed with their origin, with copies removed in the last day, and its own files are not.
    /// True: a peer can tell a copy here from this server's own file, even just after the copy went.
    /// False: a peer would sync a copy back to the server it came from.
    /// </summary>
    [Fact]
    public void Copies_CopiesWithAnOrigin_AreListedWithRecentlyRemovedOnes()
    {
        _harness.AddContent("copy", change: r => (r.LocalPath, r.OriginServerId) = ("/m/Copy.mkv", "origin-1"));
        _harness.AddContent("own", change: r => r.LocalPath = "/m/Own.mkv");
        _harness.AddContent("link", change: r => (r.StorageMode, r.LocalPath, r.OriginServerId) = (StorageMode.Link, "/m/Link.strm", "origin-1"));
        _harness.Removed.NoteCopy("/m/Removed.mkv", "origin-2", DateTime.UtcNow);
        _harness.Removed.NoteCopy("/m/COPY.mkv", "origin-9", DateTime.UtcNow);

        var result = _harness.PeerRoutes().Copies(_harness.Content, _harness.UserManager, _harness.Library);

        var copies = Assert.IsType<PeerCopiesResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Copies;
        Assert.Equal(
            new[] { ("/m/Copy.mkv", "origin-1"), ("/m/Removed.mkv", "origin-2") },
            copies.Select(c => (c.Path, c.OriginServerId)).OrderBy(c => c.Path, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// A converted copy is listed while its file is as it was made, and after the file changed on disk.
    /// True: the record of its making goes along only in the first case.
    /// False: a server would take a changed file for a copy of the original.
    /// </summary>
    [Theory]
    [InlineData(1234, true)]
    [InlineData(1233, false)]
    public void Copies_ConvertedCopy_CarriesItsRecordWhileUnchanged(long size, bool told)
    {
        var made = new ConversionRecord(9000, "HEVC");
        _harness.AddContent("copy", change: r => (r.LocalPath, r.OriginServerId, r.SourcePath, r.SourceSize, r.ConvertedSize, r.ConvertedFrom, r.Conversion) = (_file, "origin-1", "/src/Film.avi", 9000, size, 9000, made));
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetVirtualFolders), _ => new List<VirtualFolderInfo> { new() { ItemId = Library.ToString("N"), Locations = new[] { _harness.TempDir } } });
        _harness.LibraryStub.Answer(nameof(ILibraryManager.FindByPath), _ => new Movie { Id = ItemId, Path = _file });

        var result = _harness.PeerRoutes().Copies(_harness.Content, _harness.UserManager, _harness.Library);

        var answer = Assert.IsType<PeerCopiesResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var copy = Assert.Single(answer.Copies);
        Assert.Equal((true, size, told ? made : null), (copy.Converted, copy.Size, copy.Conversion));
        Assert.NotNull(answer.Load);
    }

    /// <summary>
    /// A play asks by path for an original this server holds only as a converted copy.
    /// True: the original is refused, and the copy is named beside the refusal with its record and its own size, unless its file changed or its tracks are out of place.
    /// False: a caller would take the copy for the original.
    /// </summary>
    [Theory]
    [InlineData("whole", true)]
    [InlineData("changed", false)]
    [InlineData("tracks", false)]
    [InlineData("download", false)]
    public void CheckStream_ConvertedCopy_IsOfferedBesideARefusal(string state, bool offered)
    {
        var made = new ConversionRecord(9000, "HEVC");
        _harness.AddContent("copy", change: r => (r.LocalPath, r.OriginServerId, r.SourcePath, r.SourceSize, r.ConvertedSize, r.ConvertedFrom, r.Conversion) = (_file, "origin-1", "/src/Film.avi", 9000, state == "changed" ? 1 : 1234, 9000, made));
        var (sources, stub) = InterfaceStub.Create<IMediaSourceManager>();
        stub.Answer(nameof(IMediaSourceManager.GetMediaStreams), _ => new List<MediaStream> { new() { Type = MediaStreamType.Video, Index = state == "tracks" ? 1 : 0 }, new() { Type = MediaStreamType.Audio, Index = state == "tracks" ? 0 : 1 } });
        BaseItem.MediaSourceManager = sources;
        _harness.LibraryStub.Answer(nameof(ILibraryManager.FindByPath), args => args[0] as string == _file ? new Movie { Id = ItemId, Path = _file, RunTimeTicks = 99 } : null);

        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { Path = Path.ChangeExtension(_file, ".avi"), Probe = true, Download = state == "download" }, Policy(), _harness.Library);

        var body = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.False(body.Allowed);
        Assert.Null(body.ItemId);
        Assert.Equal(offered, body.Copy is not null);
        if (body.Copy is { } copy)
        {
            Assert.Equal((ItemId.ToString("N"), 1234L, ".mkv", made), (copy.ItemId, copy.Size, copy.Extension, copy.Conversion));
        }
    }

    /// <summary>
    /// A play asks by path, and the file with that very name is a converted copy, or the original beside a converted copy.
    /// True: the copy is refused as the original, and a real original is served as always.
    /// False: a converted copy would stream as the original, or a server would hide the original it has.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheckStream_SameNamedFile_IsToldFromItsCopy(bool isCopy)
    {
        var copyPath = isCopy ? _file : Path.ChangeExtension(_file, ".mp4");
        _harness.AddContent("copy", change: r => (r.LocalPath, r.OriginServerId, r.SourcePath, r.SourceSize, r.ConvertedSize) = (copyPath, "origin-1", "/src/Film" + Path.GetExtension(copyPath), 1234, 1234));
        _harness.LibraryStub.Answer(nameof(ILibraryManager.FindByPath), args => args[0] as string == _file ? new Movie { Id = ItemId, Path = _file, RunTimeTicks = 99 } : null);

        var result = _harness.PeerRoutes().CheckStream(new LinkStreamCheckRequest { Path = _file, Probe = true }, Policy(), _harness.Library);

        var body = Assert.IsType<LinkStreamCheckResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(!isCopy, body.Allowed);
        Assert.Null(body.Copy);
    }

    /// <summary>
    /// A connection held to a Plays as user hears whose file a removed copy was while Jellyfin still lists it and that user may see it.
    /// True: a peer that still sees the film leaves it to the server it came from.
    /// False: a peer would queue a film that is gone, fail to download it, and leave an empty folder.
    /// </summary>
    [Fact]
    public void Copies_RemovedCopyStillListed_IsToldToACallerWithAPlaysAsUser()
    {
        var user = new Jellyfin.Database.Implementations.Entities.User("viewer", "Default", "Default");
        _harness.UserManagerStub.Answer(nameof(IUserManager.GetUserById), _ => user);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.FindByPath), args => args[0] as string == "/m/Listed.mkv" ? new VisibleMovie { Id = Guid.NewGuid(), Path = "/m/Listed.mkv" } : null);
        _harness.Removed.NoteCopy("/m/Listed.mkv", "origin-1", DateTime.UtcNow);
        _harness.Removed.NoteCopy("/m/Unlisted.mkv", "origin-1", DateTime.UtcNow);

        var result = ScopedRoutes().Copies(_harness.Content, _harness.UserManager, _harness.Library);

        var copy = Assert.Single(Assert.IsType<PeerCopiesResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Copies);
        Assert.Equal(("/m/Listed.mkv", "origin-1"), (copy.Path, copy.OriginServerId));
    }

    // Jellyfin's own visibility check reads the library behind the item, which these tests do not have.
    private sealed class VisibleMovie : Movie
    {
        public override bool IsVisible(Jellyfin.Database.Implementations.Entities.User user, bool skipAllowedTagsCheck = false) => true;
    }

    /// <summary>
    /// A standard user's key whose user is gone reads no links and no copies.
    /// True: a scoped key learns no paths its user cannot see.
    /// False: a standard user's key could list every linked and copied path on this server.
    /// </summary>
    [Fact]
    public void LinksAndCopies_ScopedCallerWhoseUserIsGone_ReadNothing()
    {
        _harness.AddContent("link", change: r => (r.StorageMode, r.LocalPath) = (StorageMode.Link, "/m/Film.strm"));
        _harness.AddContent("copy", change: r => (r.LocalPath, r.OriginServerId) = ("/m/Copy.mkv", "origin-1"));
        _harness.Removed.NoteCopy("/m/Removed.mkv", "origin-2", DateTime.UtcNow);
        var controller = ScopedRoutes();

        var links = controller.Links(_harness.Content, _harness.UserManager, _harness.Library);
        var copies = controller.Copies(_harness.Content, _harness.UserManager, _harness.Library);

        Assert.Empty(Assert.IsType<PeerLinksResponse>(Assert.IsType<OkObjectResult>(links.Result).Value).Links);
        Assert.Empty(Assert.IsType<PeerCopiesResponse>(Assert.IsType<OkObjectResult>(copies.Result).Value).Copies);
    }

    /// <summary>
    /// The removed items since a time are listed, only from libraries offered to the caller.
    /// True: a peer learns which of its copies' sources left, and hears nothing of other libraries.
    /// False: a peer would keep copies of removed files, or learn of libraries it is not offered.
    /// </summary>
    [Fact]
    public void Changes_RemovedSinceATime_AreListedFromOfferedLibraries()
    {
        var now = DateTime.UtcNow;
        _harness.Removed.Note("old", "/m/Old.mkv", now.AddDays(-3));
        _harness.Removed.Note("recent", "/m/Recent.mkv", now.AddMinutes(-5));
        _harness.Removed.Note("elsewhere", "/private/Other.mkv", now.AddMinutes(-5));
        _harness.Removed.Note("pathless", null, now.AddMinutes(-5));
        var controller = _harness.PeerRoutes();

        var recent = Assert.IsType<PeerChangesResponse>(Assert.IsType<OkObjectResult>(controller.Changes(now.AddHours(-1), _harness.Removed, _harness.Library).Result).Value);
        var all = Assert.IsType<PeerChangesResponse>(Assert.IsType<OkObjectResult>(controller.Changes(DateTime.SpecifyKind(now.AddDays(-10), DateTimeKind.Unspecified), _harness.Removed, _harness.Library).Result).Value);
        var future = Assert.IsType<PeerChangesResponse>(Assert.IsType<OkObjectResult>(controller.Changes(now.AddDays(1), _harness.Removed, _harness.Library).Result).Value);

        Assert.Equal(new[] { "recent" }, recent.RemovedItemIds);
        Assert.Equal(new[] { "old", "recent" }, all.RemovedItemIds.OrderBy(i => i, StringComparer.Ordinal).ToArray());
        Assert.Empty(future.RemovedItemIds);
    }

    /// <summary>
    /// A changes request without a time is refused with 400.
    /// True: the caller must say how far back it needs.
    /// False: a missing time would list every removal ever recorded.
    /// </summary>
    [Fact]
    public void Changes_NoSinceTime_Answers400()
    {
        var result = _harness.PeerRoutes().Changes(null, _harness.Removed, _harness.Library);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    /// <summary>
    /// Each link route answers its own verbs and path, and checks the caller's protocol.
    /// True: every link route is reached only by a peer that speaks this server's protocol, through the controller's Whitelist guard.
    /// False: a mismatched peer could stream files or read link facts.
    /// </summary>
    [Theory]
    [InlineData(nameof(PeerController.Stream), "GET,HEAD", "Items/{itemId}/Stream")]
    [InlineData(nameof(PeerController.CheckStream), "POST", "Links/Check")]
    [InlineData(nameof(PeerController.Playback), "POST", "Playback")]
    [InlineData(nameof(PeerController.DescribeLinks), "POST", "Links/Describe")]
    [InlineData(nameof(PeerController.LinkImage), "GET", "Links/{itemId}/Images/{kind}/{index}")]
    [InlineData(nameof(PeerController.Links), "GET", "Links")]
    [InlineData(nameof(PeerController.Changes), "GET", "Changes")]
    [InlineData(nameof(PeerController.Copies), "GET", "Copies")]
    public void Route_CarriesItsVerbsPathAndProtocolCheck(string action, string verbs, string template)
    {
        var method = ControllerRouteAssert.Route(typeof(PeerController), action, verbs, template);

        Assert.NotNull(method.GetCustomAttribute<RequireCompatibleProtocolAttribute>());
        Assert.NotNull(typeof(PeerController).GetCustomAttribute<ZooidSignedAttribute>());
    }

    private PeerController ScopedRoutes()
    {
        _peer.PlaysAsUserId = Scoped.ToString("N");
        return _harness.PeerRoutes();
    }

    private static ILinkRegistry Registry() => InterfaceStub.Create<ILinkRegistry>().Proxy;

    private LinkPolicy Policy() => new(_harness.Library, _harness.UserManager, Catalog(), _sessions);

    private CatalogService Catalog()
        => new(_harness.Library, InterfaceStub.Create<MediaBrowser.Controller.Dto.IDtoService>().Proxy, _harness.UserManager, _harness.Config);

    private LinkPlaybackSessions PlaybackSessions()
        => new(_sessionManager, _harness.Library, _harness.UserManager, Catalog(), _harness.Config, NullLogger<LinkSessionController>.Instance);

    private Task<ActionResult<PeerLinkDescribeResponse>> Describe(PeerLinkDescribeRequest request)
        => _harness.PeerRoutes().DescribeLinks(request, _harness.Library, _harness.UserManager, _mediaSources, _chapters, _trickplay);

    private string ChapterImage()
    {
        var path = Path.Combine(_harness.TempDir, "chapter-0.jpg");
        File.WriteAllBytes(path, new byte[] { 0xFF, 0xD8, 0xFF });
        _chaptersStub.Answer(nameof(IChapterManager.GetChapters), _ => new List<ChapterInfo> { new() { ImagePath = path } });
        return path;
    }

    private void Arrange(string scenario)
    {
        if (scenario == "file-deleted")
        {
            File.Delete(_file);
        }

        if (scenario == "is-a-link")
        {
            var link = Path.Combine(_harness.TempDir, "Film.strm");
            File.WriteAllText(link, "http://127.0.0.1:8096/Zooid/Videos/abc?k=secret");
            _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), _ => new Movie { Id = ItemId, Path = link });
        }
    }

    /// <summary>
    /// A converted copy is listed beside a plain one.
    /// True: it is marked, and names its original's path when this server had it converted.
    /// False: a third server would take a smaller copy for a changed original.
    /// </summary>
    [Fact]
    public void Copies_ConvertedCopy_IsMarked()
    {
        _harness.AddContent("own", change: r => (r.LocalPath, r.SourcePath, r.OriginServerId, r.ConvertedSize, r.ConvertedFrom) = ("/m/A.mp4", "/src/A.mkv", "o", 4, 9));
        _harness.AddContent("passed", change: r => (r.LocalPath, r.SourcePath, r.OriginServerId, r.ConvertedSize) = ("/m/B.mp4", "/src/B.mp4", "o", 4));
        _harness.AddContent("plain", change: r => (r.LocalPath, r.OriginServerId) = ("/m/C.mkv", "o"));

        var result = _harness.PeerRoutes().Copies(_harness.Content, _harness.UserManager, _harness.Library);

        var copies = Assert.IsType<PeerCopiesResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Copies;
        Assert.Equal(
            new[] { ("/m/A.mp4", true, "/m/A.mkv"), ("/m/B.mp4", true, null), ("/m/C.mkv", false, null) },
            copies.Select(c => (c.Path, c.Converted, c.OriginalPath)).OrderBy(c => c.Path, StringComparer.Ordinal).ToArray());
    }
}
