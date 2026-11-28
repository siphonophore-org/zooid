using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mime;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The content routes connections copy files through, in place of Jellyfin's own download API.
/// Only items in the libraries offered to the connection are served, and only when its Plays as user, if one is set, may download.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Content")]
[Produces(MediaTypeNames.Application.Json)]
public class ZooidContentController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly CatalogService _catalog;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidContentController"/> class.
    /// </summary>
    /// <param name="library">Finds items.</param>
    /// <param name="catalog">Says what each connection is offered and who it reads as.</param>
    public ZooidContentController(ILibraryManager library, CatalogService catalog)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(catalog);
        _library = library;
        _catalog = catalog;
    }

    /// <summary>
    /// Serves an item's file, with ranges, so a copy that stopped can resume where it left off.
    /// The answer carries a validator, so a resume of a file that changed since starts over.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The file, 403 when the Plays as user may not download, or 404 when the item is not offered.</returns>
    [ZooidStream]
    [HttpGet("File/{itemId}")]
    [HttpHead("File/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult File([FromRoute] Guid itemId)
    {
        var (item, refusal) = Downloadable(itemId);
        if (item is null)
        {
            return refusal!;
        }

        if (string.IsNullOrEmpty(item.Path) || !System.IO.File.Exists(item.Path))
        {
            return NotFound();
        }

        return Serve(item.Path);
    }

    /// <summary>
    /// Serves an external subtitle file of an item, as it is stored beside the item's file.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="streamIndex">The subtitle's media stream index.</param>
    /// <returns>The file, 403 when the Plays as user may not download, or 404 when the item or subtitle is not there.</returns>
    [ZooidStream]
    [HttpGet("Companion/{itemId}/{streamIndex}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Companion([FromRoute] Guid itemId, [FromRoute] int streamIndex)
    {
        var (item, refusal) = Downloadable(itemId);
        if (item is null)
        {
            return refusal!;
        }

        var stream = item.GetMediaStreams().FirstOrDefault(s => s.Index == streamIndex && s.IsExternal && s.Type == MediaStreamType.Subtitle);
        if (stream is null || string.IsNullOrEmpty(stream.Path) || !System.IO.File.Exists(stream.Path))
        {
            return NotFound();
        }

        return Serve(stream.Path);
    }

    /// <summary>
    /// Builds a validator from a file's size and last write time, which changes whenever the file is replaced.
    /// </summary>
    /// <param name="length">The file's size in bytes.</param>
    /// <param name="lastWriteUtc">The file's last write time, in UTC.</param>
    /// <returns>The strong entity tag.</returns>
    public static EntityTagHeaderValue TagOf(long length, DateTime lastWriteUtc) =>
        new("\"" + length.ToString("x", CultureInfo.InvariantCulture) + "-" + lastWriteUtc.Ticks.ToString("x", CultureInfo.InvariantCulture) + "\"");

    private PhysicalFileResult Serve(string path)
    {
        var info = new FileInfo(path);
        var mime = MediaBrowser.Model.Net.MimeTypes.GetMimeType(path) ?? "application/octet-stream";
        var modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        return PhysicalFile(path, mime, modified, TagOf(info.Length, info.LastWriteTimeUtc), enableRangeProcessing: true);
    }

    /// <summary>
    /// Finds an item in a library offered to the calling connection that its Plays as user, if one is set, can see and download.
    /// </summary>
    private (BaseItem? Item, IActionResult? Refusal) Downloadable(Guid itemId)
    {
        var server = ZooidCaller.Entry(HttpContext);
        if (server is null)
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden));
        }

        var item = _library.GetItemById(itemId);
        if (item is null || item.IsFolder || !_catalog.IsOffered(server, item.Id))
        {
            return (null, NotFound());
        }

        var user = _catalog.PlaysAs(server);
        if (user is null)
        {
            return (item, null);
        }

        if (!item.IsVisible(user))
        {
            return (null, NotFound());
        }

        return user.HasPermission(PermissionKind.EnableContentDownloading) ? (item, null) : (null, StatusCode(StatusCodes.Status403Forbidden, "the user this server reads as may not download"));
    }
}
