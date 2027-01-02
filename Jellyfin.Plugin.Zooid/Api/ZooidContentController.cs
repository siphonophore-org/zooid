using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mime;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The content routes connections copy files through, in place of Jellyfin's own download API.
/// Only items in the libraries offered to the connection are served, and only when its Plays as user, if one is set, may download.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Peer")]
[Produces(MediaTypeNames.Application.Json)]
public partial class ZooidContentController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly CatalogService _catalog;
    private readonly Services.Files.PieceHasher _hasher;
    private readonly IdentityStore _identity;
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidContentController"/> class.
    /// </summary>
    /// <param name="library">Finds items.</param>
    /// <param name="catalog">Says what each connection is offered and who it reads as.</param>
    /// <param name="hasher">Makes and keeps piece lists.</param>
    /// <param name="identity">Signs the permits a piece list comes with.</param>
    /// <param name="time">The clock permits run out by.</param>
    public ZooidContentController(ILibraryManager library, CatalogService catalog, Services.Files.PieceHasher hasher, IdentityStore identity, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(time);
        _library = library;
        _catalog = catalog;
        _hasher = hasher;
        _identity = identity;
        _time = time;
    }

    /// <summary>
    /// Serves an item's piece list, so the copy a connection downloads can be checked piece by piece.
    /// A file not hashed yet is queued, and the answer says to ask again later. The list comes with a permit
    /// that lets the caller read the file from a holder's pool cache.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The piece hashes with the File ID and a permit in headers, 202 while they are made, 403 or 404 as for the file.</returns>
    [HttpGet("Items/{itemId}/Pieces")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Pieces([FromRoute] Guid itemId)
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

        var list = _hasher.ListFor(item.Path);
        if (list is null)
        {
            return Accepted();
        }

        Response.Headers[FileIdHeader] = list.FileId;
        Response.Headers[FilePermit.Header] = FilePermit.Make(_identity.Get(), ZooidCaller.Entry(HttpContext)!.PeerId, list.FileId, _time.GetUtcNow());
        return File(list.ToBytes(), "application/octet-stream");
    }

    /// <summary>
    /// Answers how often each named item was played in the last 30 days, as the number of this server's users who played it.
    /// Only items offered to the caller that its Plays as user, if one is set, can see are answered, and no user is named.
    /// </summary>
    /// <param name="request">The items, by their ID here.</param>
    /// <param name="users">Lists this server's users.</param>
    /// <param name="userData">Reads when each user last played an item.</param>
    /// <param name="time">The clock.</param>
    /// <returns>The plays by item ID, 400 for too many items, or 403 when the request was not signed by a connection.</returns>
    [HttpPost("Plays")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<PlaysAnswer> Plays([FromBody] PlaysRequest request, [FromServices] IUserManager users, [FromServices] IUserDataManager userData, [FromServices] TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(userData);
        ArgumentNullException.ThrowIfNull(time);
        var server = ZooidCaller.Entry(HttpContext);
        if (server is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request?.ItemIds is null || request.ItemIds.Count > PlaysRequest.MaxItems)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerTooManyItems, PlaysRequest.MaxItems));
        }

        var since = time.GetUtcNow().UtcDateTime - Services.Depots.PoolTitles.Window;
        if (!_catalog.TryViewer(server, out var viewer))
        {
            return StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.ReaderGone));
        }

        var everyone = users.GetUsers().ToList();
        var answer = new PlaysAnswer();
        foreach (var id in request.ItemIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Guid.TryParse(id, out var itemId) || _library.GetItemById(itemId) is not { IsFolder: false } item
                || !_catalog.IsOffered(server, item.Id) || (viewer is not null && !item.IsVisible(viewer)))
            {
                continue;
            }

            answer.Plays[id] = everyone.Count(user => userData.GetUserData(user, item) is { LastPlayedDate: { } played } && played >= since);
        }

        return answer;
    }

    /// <summary>The header a piece list's File ID travels in.</summary>
    public const string FileIdHeader = "X-Zooid-File-Id";

    /// <summary>
    /// Serves an item's file, with ranges, so a copy that stopped can resume where it left off.
    /// The answer carries a validator, so a resume of a file that changed since starts over.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The file, 403 when the Plays as user may not download, or 404 when the item is not offered.</returns>
    [ZooidStream]
    [HttpGet("Items/{itemId}/File")]
    [HttpHead("Items/{itemId}/File")]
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
    [HttpGet("Items/{itemId}/Companions/{streamIndex}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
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

        if (!_catalog.TryViewer(server, out var user))
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.ReaderGone)));
        }

        if (user is null)
        {
            return (item, null);
        }

        if (!item.IsVisible(user))
        {
            return (null, NotFound());
        }

        return user.HasPermission(PermissionKind.EnableContentDownloading) ? (item, null) : (null, StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.ReaderMayNotDownload)));
    }
}
