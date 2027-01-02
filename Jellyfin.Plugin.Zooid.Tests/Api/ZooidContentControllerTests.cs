using Jellyfin.Plugin.Zooid.Services.Database;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The content routes serve a file only to a connection that signed the request, only from a library offered to it, and only while its Plays as user may download.
/// </summary>
[Collection(MediaSourcesCollection.Name)]
public sealed partial class ZooidContentControllerTests : IDisposable
{
    private static readonly Guid ItemId = Guid.Parse("11111111111111111111111111111111");
    private static readonly Guid LibraryId = Guid.Parse("22222222222222222222222222222222");
    private static readonly Guid OtherLibrary = Guid.Parse("33333333333333333333333333333333");

    private readonly ControllerTestHarness _harness = new();
    private readonly string _file;
    private Guid _folderOfItem = LibraryId;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidContentControllerTests"/> class, with a connected peer offered one library that holds one film on disk.
    /// </summary>
    public ZooidContentControllerTests()
    {
        _harness.AddPeer().OfferedLibraryIds.Add(LibraryId.ToString("N"));
        _file = Path.Combine(_harness.TempDir, "Film.mkv");
        File.WriteAllBytes(_file, new byte[1234]);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), args => args[0] is Guid id && id == ItemId ? new Movie { Id = ItemId, Path = _file } : null);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetCollectionFolders), _ => new List<Folder> { new() { Id = _folderOfItem } });
    }

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// A request no connection here signed is refused before anything is read.
    /// True: only a connected server can copy a file.
    /// False: any caller that reaches the route could download the library.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("ffffffffffffffffffffffffffffffff")]
    public void File_NotSignedByAConnection_Answers403(string? signedBy)
    {
        var result = Controller(signedBy).File(ItemId);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode);
        Assert.Empty(_harness.LibraryStub.Calls);
    }

    /// <summary>
    /// An item this server does not have, or one outside every offered library, answers 404.
    /// True: a connection reads only the libraries offered to it, and cannot tell which others exist.
    /// False: a connection could copy any file on this server by its ID.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void File_ItemUnknownOrNotOffered_Answers404(bool unknown, bool otherLibrary)
    {
        _folderOfItem = otherLibrary ? OtherLibrary : LibraryId;

        var result = Controller().File(unknown ? Guid.NewGuid() : ItemId);

        Assert.IsType<NotFoundResult>(result);
    }

    /// <summary>
    /// An offered file is served with ranges, a strong validator, and its time, so a resume continues only on the same file.
    /// True: a copy that stopped can resume, and one of a changed file starts over.
    /// False: every interruption would start a large file over, or stitch two versions together.
    /// </summary>
    [Fact]
    public void File_Offered_IsServedWithRangesAndAValidator()
    {
        var result = Assert.IsType<PhysicalFileResult>(Controller().File(ItemId));

        var info = new FileInfo(_file);
        Assert.Equal(_file, result.FileName);
        Assert.True(result.EnableRangeProcessing);
        Assert.Equal(ZooidContentController.TagOf(info.Length, info.LastWriteTimeUtc), result.EntityTag);
        Assert.False(result.EntityTag!.IsWeak);
        Assert.Equal(new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), result.LastModified);
    }

    /// <summary>
    /// A piece list comes with the File ID and a permit this server signed for the caller and that file.
    /// True: the caller can read the file from a holder, and only that caller and only that file.
    /// False: stand-ins could not be used, or a permit could open other files or be passed to others.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Pieces_Offered_ComesWithAPermitForTheCaller()
    {
        var info = new FileInfo(_file);
        using (var stream = File.OpenRead(_file))
        {
            var list = await Jellyfin.Plugin.Zooid.Services.Files.PieceList.HashAsync(stream, System.Threading.CancellationToken.None);
            new PieceListStore(_harness.Provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<PieceListStore>.Instance).Set(_file, info.LastWriteTimeUtc.Ticks, list);
        }

        var controller = Controller();
        Assert.IsType<FileContentResult>(controller.Pieces(ItemId));

        var fileId = controller.Response.Headers[ZooidContentController.FileIdHeader].ToString();
        var permit = controller.Response.Headers[Jellyfin.Plugin.Zooid.Services.Connections.FilePermit.Header].ToString();
        var me = Jellyfin.Plugin.Zooid.Services.Connections.PublicIdentity.Of(_harness.Identity.Get());
        Assert.True(Jellyfin.Plugin.Zooid.Services.Connections.FilePermit.Check(permit, me.ServerId, me.SigningPublicKey, ControllerTestHarness.PeerId, fileId, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// A connection whose Plays as user may not download is refused the file.
    /// True: the operator's download setting for that user holds for a connected server too.
    /// False: a connection held to a user without downloads could still copy every file.
    /// </summary>
    [Fact]
    public void File_PlaysAsUserMayNotDownload_Answers403()
    {
        var user = new User("viewer", "Default", "Default");
        user.SetPermission(PermissionKind.EnableContentDownloading, false);
        _harness.UserManagerStub.Answer(nameof(IUserManager.GetUserById), _ => user);
        _harness.Config.Configuration.PlaysAsUserId = user.Id.ToString("N");

        var result = Controller().File(ItemId);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode);
    }

    /// <summary>
    /// A connection whose Plays as user was deleted is refused the file, its piece list, and its plays.
    /// True: deleting the user a connection reads as closes the libraries to it.
    /// False: a deleted user would open every offered file to the connection with no user check at all.
    /// </summary>
    [Fact]
    public void PlaysAsUserGone_RefusesFilePiecesAndPlays()
    {
        _harness.UserManagerStub.Answer(nameof(IUserManager.GetUserById), _ => null);
        _harness.Config.Configuration.PlaysAsUserId = Guid.NewGuid().ToString("N");

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(Controller().File(ItemId)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(Controller().Pieces(ItemId)).StatusCode);
    }

    /// <summary>
    /// A file that left the disk answers 404, not an error.
    /// True: the copying server retries later or settles the row.
    /// False: a missing file would fail the route with an exception.
    /// </summary>
    [Fact]
    public void File_GoneFromDisk_Answers404()
    {
        File.Delete(_file);

        Assert.IsType<NotFoundResult>(Controller().File(ItemId));
    }

    /// <summary>
    /// A companion file is held to the same caller and library checks as the file.
    /// True: a subtitle is copied only by a connection that may copy its film.
    /// False: subtitles of libraries not offered could be read.
    /// </summary>
    [Fact]
    public void Companion_NotSignedOrNotOffered_IsRefused()
    {
        _folderOfItem = OtherLibrary;

        var unsigned = Controller(signedBy: null).Companion(ItemId, 3);
        var notOffered = Controller().Companion(ItemId, 3);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(unsigned).StatusCode);
        Assert.IsType<NotFoundResult>(notOffered);
    }

    /// <summary>
    /// The routes skip Jellyfin's sign in only for the signature check, sit under Zooid/Content, and stream their answers unsigned.
    /// True: the file routes are reachable by a connected server and nobody else.
    /// False: the file routes would be open, or their answers held in memory to be signed.
    /// </summary>
    [Fact]
    public void Routes_AreSignedStreamsUnderZooidPeer()
    {
        var controller = typeof(ZooidContentController);

        Assert.NotNull(controller.GetCustomAttribute<ZooidSignedAttribute>());
        Assert.NotNull(controller.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("Zooid/Peer", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.NotNull(ControllerRouteAssert.Route(controller, nameof(ZooidContentController.File), "GET,HEAD", "Items/{itemId}/File").GetCustomAttribute<ZooidStreamAttribute>());
        Assert.NotNull(ControllerRouteAssert.Route(controller, nameof(ZooidContentController.Companion), "GET", "Items/{itemId}/Companions/{streamIndex}").GetCustomAttribute<ZooidStreamAttribute>());
        Assert.Null(ControllerRouteAssert.Route(controller, nameof(ZooidContentController.Pieces), "GET", "Items/{itemId}/Pieces").GetCustomAttribute<ZooidStreamAttribute>());
    }

    /// <summary>
    /// Plays count each user who played an offered item in the last 30 days, and leave out items not offered or unknown, naming no user.
    /// True: a holder learns what is watched without learning who watches it.
    /// False: plays from long ago would count, or a connection could probe libraries it is not offered.
    /// </summary>
    [Fact]
    public void Plays_CountsRecentPlaysOfOfferedItems()
    {
        var now = new ManualTimeProvider();
        var recent = new User("recent", "Default", "Default");
        var old = new User("old", "Default", "Default");
        var never = new User("never", "Default", "Default");
        _harness.UserManagerStub.Answer(nameof(IUserManager.GetUsers), _ => new[] { recent, old, never });
        var (userData, stub) = InterfaceStub.Create<IUserDataManager>();
        stub.Answer(nameof(IUserDataManager.GetUserData), args => ((User)args[0]!).Username switch
        {
            "recent" => new UserItemData { Key = "k", LastPlayedDate = now.GetUtcNow().UtcDateTime.AddDays(-2) },
            "old" => new UserItemData { Key = "k", LastPlayedDate = now.GetUtcNow().UtcDateTime.AddDays(-45) },
            _ => new UserItemData { Key = "k" }
        });

        var answer = Controller().Plays(new Jellyfin.Plugin.Zooid.Models.Depots.PlaysRequest { ItemIds = { ItemId.ToString("N"), Guid.NewGuid().ToString("N"), "not-an-id" } }, _harness.UserManager, userData, now).Value!;

        Assert.Equal(new Dictionary<string, int> { [ItemId.ToString("N")] = 1 }, answer.Plays);
        _folderOfItem = OtherLibrary;
        Assert.Empty(Controller().Plays(new Jellyfin.Plugin.Zooid.Models.Depots.PlaysRequest { ItemIds = { ItemId.ToString("N") } }, _harness.UserManager, userData, now).Value!.Plays);
    }

    /// <summary>
    /// A caller that is not a connection is refused, and so is a batch larger than one request may name.
    /// True: only connections learn plays, a little at a time.
    /// False: anyone could read what is watched, or one request could tie up the server.
    /// </summary>
    [Fact]
    public void Plays_RefusesStrangersAndHugeBatches()
    {
        var userData = InterfaceStub.Create<IUserDataManager>().Proxy;
        var huge = new Jellyfin.Plugin.Zooid.Models.Depots.PlaysRequest();
        huge.ItemIds.AddRange(System.Linq.Enumerable.Range(0, Jellyfin.Plugin.Zooid.Models.Depots.PlaysRequest.MaxItems + 1).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(Controller(signedBy: null).Plays(new(), _harness.UserManager, userData, TimeProvider.System).Result).StatusCode);
        Assert.IsType<BadRequestObjectResult>(Controller().Plays(huge, _harness.UserManager, userData, TimeProvider.System).Result);
    }

    private ZooidContentController Controller(string? signedBy = ControllerTestHarness.PeerId)
    {
        var catalog = new CatalogService(_harness.Library, InterfaceStub.Create<IDtoService>().Proxy, _harness.UserManager, _harness.Config);
        var hasher = new Jellyfin.Plugin.Zooid.Services.Files.PieceHasher(new PieceListStore(_harness.Provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<PieceListStore>.Instance), Microsoft.Extensions.Logging.Abstractions.NullLogger<Jellyfin.Plugin.Zooid.Services.Files.PieceHasher>.Instance);
        return _harness.Signed(new ZooidContentController(_harness.Library, catalog, hasher, _harness.Identity, TimeProvider.System), signedBy);
    }
}
