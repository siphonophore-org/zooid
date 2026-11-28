using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The metadata routes answer a connection that signed the request, about items in libraries offered to it and about people, and about nothing else.
/// </summary>
public sealed class ZooidMetadataControllerTests : IDisposable
{
    private static readonly Guid FilmId = Guid.Parse("11111111111111111111111111111111");
    private static readonly Guid PersonId = Guid.Parse("44444444444444444444444444444444");
    private static readonly Guid LibraryId = Guid.Parse("22222222222222222222222222222222");
    private static readonly Guid OtherLibrary = Guid.Parse("33333333333333333333333333333333");

    private readonly ControllerTestHarness _harness = new();
    private readonly string _poster;
    private readonly string _backdrop;
    private Guid _folderOfFilm = LibraryId;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidMetadataControllerTests"/> class, with a connected peer offered one library that holds a film with a poster and two backdrops, and one person.
    /// </summary>
    public ZooidMetadataControllerTests()
    {
        _harness.AddPeer().OfferedLibraryIds.Add(LibraryId.ToString("N"));
        _poster = Path.Combine(_harness.TempDir, "poster.jpg");
        _backdrop = Path.Combine(_harness.TempDir, "backdrop.png");
        File.WriteAllBytes(_poster, new byte[12]);
        File.WriteAllBytes(_backdrop, new byte[34]);
        var film = new Movie
        {
            Id = FilmId,
            ImageInfos = new[]
            {
                new ItemImageInfo { Path = _poster, Type = ImageType.Primary, Width = 100, Height = 150 },
                new ItemImageInfo { Path = _backdrop, Type = ImageType.Backdrop },
                new ItemImageInfo { Path = _backdrop, Type = ImageType.Backdrop }
            }
        };
        var person = new Person { Id = PersonId, ImageInfos = new[] { new ItemImageInfo { Path = _poster, Type = ImageType.Primary } } };
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), args => args[0] is Guid id ? (id == FilmId ? film : id == PersonId ? person : null) : null);
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetCollectionFolders), _ => new List<Folder> { new() { Id = _folderOfFilm } });
    }

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// An offered item's images are listed in Jellyfin's shape, with each backdrop numbered and the size read from disk.
    /// True: the copying server sees which images changed and asks for each by its index.
    /// False: a changed image would go unseen, or the wrong backdrop would be copied.
    /// </summary>
    [Fact]
    public void Images_OfferedItem_ListsEachImage()
    {
        var result = Controller().Images(FilmId);

        var images = Assert.IsAssignableFrom<IReadOnlyList<ImageInfo>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(3, images.Count);
        var poster = images.Single(i => i.ImageType == ImageType.Primary);
        Assert.Equal((null, 100, 150, 12L, "tag"), (poster.ImageIndex, poster.Width, poster.Height, poster.Size, poster.ImageTag));
        Assert.Equal(new int?[] { 0, 1 }, images.Where(i => i.ImageType == ImageType.Backdrop).Select(i => i.ImageIndex));
    }

    /// <summary>
    /// A request no connection here signed, an unknown item, and an item outside every offered library are refused.
    /// True: a connection reads only what it is offered, and cannot tell which other items exist.
    /// False: any caller, or any connection, could read every item's artwork.
    /// </summary>
    [Fact]
    public void Images_UnsignedUnknownOrNotOffered_AreRefused()
    {
        var unsigned = Controller(signedBy: null).Images(FilmId);
        var unknown = Controller().Images(Guid.NewGuid());
        _folderOfFilm = OtherLibrary;
        var notOffered = Controller().Images(FilmId);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(unsigned.Result).StatusCode);
        Assert.IsType<NotFoundResult>(unknown.Result);
        Assert.IsType<NotFoundResult>(notOffered.Result);
    }

    /// <summary>
    /// A person's images are answered for any connection offered a library, since people belong to no library, and to none offered nothing.
    /// True: the People sync copies portraits from a connected server.
    /// False: portraits would never copy, or a connection offered nothing could read them.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Images_Person_IsAnsweredOnlyWhenALibraryIsOffered(bool offered)
    {
        if (!offered)
        {
            _harness.Config.Configuration.Servers[0].OfferedLibraryIds.Clear();
        }

        var result = Controller().Images(PersonId);

        Assert.Equal(offered, result.Result is OkObjectResult);
    }

    /// <summary>
    /// One image is streamed as stored, by its type and index, with ranges, and a type the item lacks answers 404.
    /// True: the copying server downloads the exact image it listed.
    /// False: the wrong backdrop would be copied, or a missing image would fail with an error.
    /// </summary>
    [Fact]
    public void Image_ByTypeAndIndex_StreamsThatFile()
    {
        var poster = Assert.IsType<PhysicalFileResult>(Controller().Image(FilmId, ImageType.Primary, null));
        var backdrop = Assert.IsType<PhysicalFileResult>(Controller().Image(FilmId, ImageType.Backdrop, 1));
        var missing = Controller().Image(FilmId, ImageType.Logo, null);

        Assert.Equal((_poster, "image/jpeg", true), (poster.FileName, poster.ContentType, poster.EnableRangeProcessing));
        Assert.Equal((_backdrop, "image/png"), (backdrop.FileName, backdrop.ContentType));
        Assert.IsType<NotFoundResult>(missing);
    }

    /// <summary>
    /// The routes skip Jellyfin's sign in only for the signature check, sit under Zooid/Metadata, and stream only the image itself unsigned.
    /// True: the list is signed like any answer, and the image bytes flow without being held in memory.
    /// False: the routes would be open, or an image would be buffered to be signed.
    /// </summary>
    [Fact]
    public void Routes_AreSignedUnderZooidMetadata()
    {
        var controller = typeof(ZooidMetadataController);

        Assert.NotNull(controller.GetCustomAttribute<ZooidSignedAttribute>());
        Assert.NotNull(controller.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("Zooid/Metadata", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Null(ControllerRouteAssert.Route(controller, nameof(ZooidMetadataController.Images), "GET", "Images/{itemId}").GetCustomAttribute<ZooidStreamAttribute>());
        Assert.NotNull(ControllerRouteAssert.Route(controller, nameof(ZooidMetadataController.Image), "GET,HEAD", "Images/{itemId}/{imageType}/{imageIndex?}").GetCustomAttribute<ZooidStreamAttribute>());
    }

    private ZooidMetadataController Controller(string? signedBy = ControllerTestHarness.PeerId)
    {
        var catalog = new CatalogService(_harness.Library, InterfaceStub.Create<IDtoService>().Proxy, _harness.UserManager, _harness.Config);
        var (images, imagesStub) = InterfaceStub.Create<IImageProcessor>();
        imagesStub.Answer(nameof(IImageProcessor.GetImageCacheTag), _ => "tag");
        return _harness.Signed(new ZooidMetadataController(_harness.Library, catalog, images), signedBy);
    }
}
