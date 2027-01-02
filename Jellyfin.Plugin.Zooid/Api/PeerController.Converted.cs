using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>The routes a linking server streams a converted video through, with the same checks and limits as the original's stream.</summary>
public partial class PeerController
{
    /// <summary>Opens a converted stream of one of this server's videos for a viewer on the linking server.</summary>
    /// <param name="itemId">The item's ID on this server.</param>
    /// <param name="request">The format and the viewer.</param>
    /// <param name="policy">Decides whether the connection may stream the file.</param>
    /// <param name="streams">Converts the video.</param>
    /// <returns>The stream, with no ID when the original is streamed, or 400 or 403 with the reason.</returns>
    [HttpPost("Items/{itemId}/ConvertedStream")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<ConvertedStreamAnswer> OpenConvertedStream([FromRoute] Guid itemId, [FromBody] ConvertedStreamRequest request, [FromServices] LinkPolicy policy, [FromServices] ConvertedStreams streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var (peer, verdict, refusal) = MayStream(itemId, request?.ViewerId, policy);
        if (peer is null)
        {
            return (ActionResult)refusal!;
        }

        if (request?.Wish?.Checked() is not { } wish)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.ConversionFormatUnknown));
        }

        return ConversionSource.Of(verdict!.Item!) is { } source ? streams.Open(peer.PeerId, verdict.ViewerId!, source, wish) : new ConvertedStreamAnswer();
    }

    /// <summary>Sends one segment of a converted stream, and waits while it is made.</summary>
    /// <param name="itemId">The item's ID on this server.</param>
    /// <param name="streamId">The converted stream's ID.</param>
    /// <param name="track">The track, counted from the video at 0.</param>
    /// <param name="segment">The segment, or -1 for the track's header.</param>
    /// <param name="viewerId">The opaque ID of the viewer.</param>
    /// <param name="policy">Decides whether the connection may stream the file.</param>
    /// <param name="sessions">Counts the open link streams against the limits.</param>
    /// <param name="streams">Converts the video.</param>
    /// <param name="statistics">Counts a stream that starts, for the Statistics page.</param>
    /// <returns>The segment, 403 with the reason, or 404 when there is no such segment.</returns>
    [ZooidStream]
    [HttpGet("Items/{itemId}/ConvertedStream/{streamId}/{track:int}/{segment:int}")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ConvertedSegment(
        [FromRoute] Guid itemId,
        [FromRoute] string streamId,
        [FromRoute] int track,
        [FromRoute] int segment,
        [FromQuery] string? viewerId,
        [FromServices] LinkPolicy policy,
        [FromServices] LinkSessions sessions,
        [FromServices] ConvertedStreams streams,
        [FromServices] Services.Database.SyncStatisticsStore? statistics = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(streams);
        var (peer, verdict, refusal) = MayStream(itemId, viewerId, policy);
        if (peer is null)
        {
            return refusal!;
        }

        // The limits are checked again under the lock that opens the stream.
        var item = verdict!.Item!;
        var handle = sessions.TryOpen(peer.Key, verdict.ViewerId!, LinkSessions.CountedAs(item.Id, item.Path), peer.LinkMaxStreams, out var started);
        if (handle is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.LinkSourceLimitReached));
        }

        HttpContext.Response.RegisterForDispose(handle);
        if (started)
        {
            CountLinkStream(statistics, peer.Key);
        }

        var file = await streams.OpenSegmentAsync(peer.PeerId, verdict.ViewerId!, item.Id, streamId, track, segment, HttpContext.RequestAborted).ConfigureAwait(false);
        if (file is null)
        {
            return NotFound();
        }

        var speed = peer.GetLinkStreamSpeedBytes(_configManager.Configuration.IsInBandwidthSchedule());
        return new FileStreamResult(speed <= 0 ? file : new ThrottledReadStream(file, sessions.SpeedFor(peer.Key, verdict.ViewerId, false, speed)), track == 0 ? "video/mp4" : "audio/mp4");
    }

    /// <summary>Checks that the caller may stream an item for a viewer, as the original's stream does.</summary>
    private (SourceServer? Peer, LinkVerdict? Verdict, IActionResult? Refusal) MayStream(Guid itemId, string? viewerId, LinkPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return (null, null, refusal);
        }

        var verdict = policy.Check(peer, itemId, viewerId, false);
        if (verdict.Allowed && verdict.Item is not null && verdict.ViewerId is not null)
        {
            return (peer, verdict, null);
        }

        _logger.LogWarning("Refused a converted stream to '{Server}': {Reason}", FormatUtilities.SanitizeForLog(peer.DisplayName), FormatUtilities.SanitizeForLog(ReasonText.English(verdict.Reason), 300));
        return (null, null, StatusCode(StatusCodes.Status403Forbidden, verdict.Reason));
    }
}
