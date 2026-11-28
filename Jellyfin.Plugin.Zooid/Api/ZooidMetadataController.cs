using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mime;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The metadata routes connections read item images through, in place of Jellyfin's own image API.
/// Only items in the libraries offered to the connection, and people, are answered.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Metadata")]
[Produces(MediaTypeNames.Application.Json)]
public class ZooidMetadataController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly CatalogService _catalog;
    private readonly IImageProcessor _images;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidMetadataController"/> class.
    /// </summary>
    /// <param name="library">Finds items.</param>
    /// <param name="catalog">Says what each connection is offered and who it reads as.</param>
    /// <param name="images">Gives each image's tag.</param>
    public ZooidMetadataController(ILibraryManager library, CatalogService catalog, IImageProcessor images)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(images);
        _library = library;
        _catalog = catalog;
        _images = images;
    }

    /// <summary>
    /// Lists an item's images, in the shape Jellyfin's own image list returns.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The images, or 404 when the item is not offered to the calling connection.</returns>
    [HttpGet("Images/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<IReadOnlyList<ImageInfo>> Images([FromRoute] Guid itemId)
    {
        var (item, refusal) = Offered(itemId);
        if (item is null)
        {
            return refusal!;
        }

        var list = new List<ImageInfo>();
        foreach (var image in item.ImageInfos.Where(i => !item.AllowsMultipleImages(i.Type)))
        {
            list.Add(InfoOf(item, image, null));
        }

        foreach (var type in item.ImageInfos.Select(i => i.Type).Distinct().Where(item.AllowsMultipleImages))
        {
            var index = 0;
            foreach (var image in item.ImageInfos.Where(i => i.Type == type))
            {
                list.Add(InfoOf(item, image, index));
                index++;
            }
        }

        return Ok(list);
    }

    /// <summary>
    /// Streams one of an item's images as it is stored.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="imageType">The image type, such as Primary.</param>
    /// <param name="imageIndex">The image's index, or null for the first.</param>
    /// <returns>The image file, or 404 when the item is not offered or has no such image.</returns>
    [ZooidStream]
    [HttpGet("Images/{itemId}/{imageType}/{imageIndex?}")]
    [HttpHead("Images/{itemId}/{imageType}/{imageIndex?}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Image([FromRoute] Guid itemId, [FromRoute] ImageType imageType, [FromRoute] int? imageIndex)
    {
        var (item, refusal) = Offered(itemId);
        if (item is null)
        {
            return refusal!;
        }

        var image = item.GetImageInfo(imageType, imageIndex ?? 0);
        if (image is null || !image.IsLocalFile || string.IsNullOrEmpty(image.Path) || !System.IO.File.Exists(image.Path))
        {
            return NotFound();
        }

        var mime = MediaBrowser.Model.Net.MimeTypes.GetMimeType(image.Path) ?? "application/octet-stream";
        return PhysicalFile(image.Path, mime, enableRangeProcessing: true);
    }

    /// <summary>
    /// Finds an item the calling connection may read: one in an offered library that its Plays as user can see, or a person.
    /// People belong to no library, so any connection with a library offered may read them.
    /// </summary>
    private (BaseItem? Item, ActionResult? Refusal) Offered(Guid itemId)
    {
        var server = ZooidCaller.Entry(HttpContext);
        if (server is null)
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden));
        }

        var item = _library.GetItemById(itemId);
        if (item is null || server.OfferedLibraryIds.Count == 0)
        {
            return (null, NotFound());
        }

        if (item is Person)
        {
            return (item, null);
        }

        if (!_catalog.IsOffered(server, item.Id))
        {
            return (null, NotFound());
        }

        if (!_catalog.TryViewer(server, out var user))
        {
            return (null, NotFound());
        }

        return user is not null && !item.IsVisible(user) ? (null, NotFound()) : (item, null);
    }

    private ImageInfo InfoOf(BaseItem item, ItemImageInfo image, int? index)
    {
        long? size = null;
        if (image.IsLocalFile && !string.IsNullOrEmpty(image.Path))
        {
            try
            {
                size = new FileInfo(image.Path).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                size = null;
            }
        }

        return new ImageInfo
        {
            ImageType = image.Type,
            ImageIndex = index,
            ImageTag = _images.GetImageCacheTag(item, image),
            Path = image.Path,
            BlurHash = image.BlurHash,
            Height = image.Height > 0 ? image.Height : null,
            Width = image.Width > 0 ? image.Width : null,
            Size = size ?? 0,
        };
    }
}
