using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>The routes a connection asks for converted downloads through, with the same access checks as the original file.</summary>
public partial class ZooidContentController
{
    /// <summary>
    /// Asks for an item's file in a format. The caller asks again until the file is ready, which also keeps its place in the converter.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="wish">The format.</param>
    /// <param name="converter">Converts the files.</param>
    /// <returns>How far the file is, 400 for a format this version does not know, or 403 or 404 as for the file.</returns>
    [HttpPost("Items/{itemId}/Converted")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<ConversionAnswer> AskConverted([FromRoute] Guid itemId, [FromBody] ConversionWish wish, [FromServices] ConversionWorker converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        var (item, refusal) = Downloadable(itemId);
        if (item is null)
        {
            return (ActionResult)refusal!;
        }

        if (wish?.Checked() is not { } safe)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.ConversionFormatUnknown));
        }

        return SourceOf(item) is { } source
            ? converter.Ask(ZooidCaller.Entry(HttpContext)!.PeerId, source, safe)
            : new ConversionAnswer { State = ConversionState.Original };
    }

    /// <summary>Serves a converted file, with ranges, so a download that stopped can resume where it left off.</summary>
    /// <param name="itemId">The item the file was converted from.</param>
    /// <param name="conversionId">The converted file's id.</param>
    /// <param name="converter">Keeps the converted files.</param>
    /// <returns>The file, 403 as for the original, or 404 when the caller has no such file.</returns>
    [ZooidStream]
    [HttpGet("Items/{itemId}/Converted/{conversionId}/File")]
    [HttpHead("Items/{itemId}/Converted/{conversionId}/File")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult ConvertedFile([FromRoute] Guid itemId, [FromRoute] string conversionId, [FromServices] ConversionWorker converter)
    {
        var (file, refusal) = Converted(itemId, conversionId, converter);
        return file is null ? refusal! : Serve(file.Path);
    }

    /// <summary>Serves a converted file's piece list, so the download can be checked piece by piece.</summary>
    /// <param name="itemId">The item the file was converted from.</param>
    /// <param name="conversionId">The converted file's id.</param>
    /// <param name="converter">Keeps the converted files.</param>
    /// <returns>The piece hashes with the File ID in a header, 403 as for the original, or 404 when the caller has no such file.</returns>
    [HttpGet("Items/{itemId}/Converted/{conversionId}/Pieces")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult ConvertedPieces([FromRoute] Guid itemId, [FromRoute] string conversionId, [FromServices] ConversionWorker converter)
    {
        var (file, refusal) = Converted(itemId, conversionId, converter);
        if (file is null)
        {
            return refusal!;
        }

        Response.Headers[FileIdHeader] = file.Pieces.FileId;
        return File(file.Pieces.ToBytes(), "application/octet-stream");
    }

    /// <summary>Says the caller is done with a converted file, so it can be deleted here.</summary>
    /// <param name="itemId">The item the file was converted from.</param>
    /// <param name="conversionId">The converted file's id.</param>
    /// <param name="converter">Keeps the converted files.</param>
    /// <returns>204, or 403 when the request was not signed by a connection.</returns>
    [HttpDelete("Items/{itemId}/Converted/{conversionId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public IActionResult ReleaseConverted([FromRoute] Guid itemId, [FromRoute] string conversionId, [FromServices] ConversionWorker converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        if (ZooidCaller.Entry(HttpContext) is not { } server)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        converter.Release(server.PeerId, itemId, conversionId);
        return NoContent();
    }

    /// <summary>Describes an item's file to the converter, or gives null for an item with no plain media file.</summary>
    private static ConversionSource? SourceOf(BaseItem item)
    {
        if (string.IsNullOrEmpty(item.Path) || !System.IO.File.Exists(item.Path) || item.IsShortcut
            || item is not (Video { VideoType: VideoType.VideoFile } or Audio))
        {
            return null;
        }

        var streams = item.GetMediaStreams().Where(s => !s.IsExternal).ToList();
        return new ConversionSource(item.Id, item.Path, item is Audio, streams, new FileInfo(item.Path).Length, TimeSpan.FromTicks(item.RunTimeTicks ?? 0));
    }

    /// <summary>Finds a converted file the caller asked for, when the caller may still download the original.</summary>
    private (ConvertedFile? File, IActionResult? Refusal) Converted(Guid itemId, string conversionId, ConversionWorker converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        var (item, refusal) = Downloadable(itemId);
        if (item is null)
        {
            return (null, refusal);
        }

        var file = converter.Find(ZooidCaller.Entry(HttpContext)!.PeerId, item.Id, conversionId);
        return file is null ? (null, NotFound()) : (file, null);
    }
}
