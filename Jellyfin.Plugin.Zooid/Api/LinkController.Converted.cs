using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Links;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>The addresses Jellyfin's ffmpeg reads a converted stream at, under the same rules as a link's own.</summary>
public partial class LinkController
{
    private const string ConvertedRoute = LinkFiles.VideoRoute + "/{linkId}/" + LinkFiles.ConvertedSegment + "/{id}";

    /// <summary>Lists the tracks and segments of a converted stream.</summary>
    /// <param name="linkId">The link's ID.</param>
    /// <param name="id">The ID of the stream's media source.</param>
    /// <param name="key">The secret the link carries.</param>
    /// <param name="conversions">The converted streams that are open.</param>
    /// <returns>The list, or the status that refuses it.</returns>
    [HttpGet(ConvertedRoute + "/" + LinkFiles.ConvertedManifest)]
    [HttpHead(ConvertedRoute + "/" + LinkFiles.ConvertedManifest)]
    public IActionResult ConvertedManifest([FromRoute] string linkId, [FromRoute] string id, [FromQuery(Name = "k")] string? key, [FromServices] LinkConversions conversions)
        => MayRead(linkId, id, key, conversions, out var conversion) is { } refused ? refused
            : conversion!.Copy is not null ? NotFound() : Content(DashManifest.Write(conversion.Stream, key!), DashManifest.ContentType);

    /// <summary>Streams a converted copy another server holds, with ranges.</summary>
    /// <param name="linkId">The link's ID.</param>
    /// <param name="id">The ID of the stream's media source.</param>
    /// <param name="key">The secret the link carries.</param>
    /// <param name="conversions">The converted streams that are open.</param>
    /// <returns>The streamed copy, or the status that refuses it.</returns>
    [HttpGet(ConvertedRoute + "/" + LinkFiles.ConvertedFile)]
    [HttpHead(ConvertedRoute + "/" + LinkFiles.ConvertedFile)]
    public async Task<IActionResult> ConvertedCopy([FromRoute] string linkId, [FromRoute] string id, [FromQuery(Name = "k")] string? key, [FromServices] LinkConversions conversions)
    {
        if (MayRead(linkId, id, key, conversions, out var conversion) is { } refused)
        {
            return refused;
        }

        if (conversion!.Copy is not { } copy)
        {
            return NotFound();
        }

        if (!_grants.Refresh(copy.LinkId, conversion.UserId))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        using var playing = _grants.Hold(linkId, conversion.UserId);
        var status = await _streamer.StreamAsync(HttpContext, copy, new LinkGrant(conversion.UserId, false, conversion.Route), copy.CopiedPath).ConfigureAwait(false);
        return status == LinkStreamer.Written ? new EmptyResult() : StatusCode(status);
    }

    /// <summary>Streams one segment of a converted stream from the server that converts it.</summary>
    /// <param name="linkId">The link's ID.</param>
    /// <param name="id">The ID of the stream's media source.</param>
    /// <param name="track">The track, counted from the video at 0.</param>
    /// <param name="segment">The segment, or -1 for the track's header.</param>
    /// <param name="key">The secret the link carries.</param>
    /// <param name="conversions">The converted streams that are open.</param>
    /// <param name="clients">Builds clients for other servers.</param>
    /// <param name="configManager">Finds the server.</param>
    /// <returns>An empty result once the segment is written, or the status that refuses it.</returns>
    [HttpGet(ConvertedRoute + "/{track:int}/{segment:int}")]
    public async Task<IActionResult> ConvertedSegment([FromRoute] string linkId, [FromRoute] string id, [FromRoute] int track, [FromRoute] int segment, [FromQuery(Name = "k")] string? key, [FromServices] LinkConversions conversions, [FromServices] ISourceServerClientFactory clients, [FromServices] IPluginConfigurationManager configManager)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(configManager);
        if (MayRead(linkId, id, key, conversions, out var conversion) is { } refused)
        {
            return refused;
        }

        if (conversion!.Copy is not null)
        {
            return NotFound();
        }

        var (route, user) = (conversion.Route, conversion.UserId);
        if (configManager.Configuration.FindServer(route.ServerKey) is not { IsEnabled: true, IsConfigured: true } server)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        using var playing = _grants.Hold(linkId, user);
        try
        {
            using var client = clients.Create(server);
            using var response = await client.OpenConvertedSegmentAsync(route.ItemId, conversion.Stream.StreamId!, track, segment, LinkViewer.IdFor(server, user), HttpContext.RequestAborted).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("'{Server}' sent no segment {Segment} of track {Track} of {Path} ({Status})", FormatUtilities.SanitizeForLog(server.DisplayName), segment, track, FormatUtilities.SanitizeForLog(conversion.Link.LinkPath), (int)response.StatusCode);
                return StatusCode((int)response.StatusCode);
            }

            Response.ContentType = track == 0 ? "video/mp4" : "audio/mp4";
            Response.ContentLength = response.Content.Headers.ContentLength;
            await response.Content.CopyToAsync(Response.Body, HttpContext.RequestAborted).ConfigureAwait(false);
            return new EmptyResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            if (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not read a converted stream of {Path} from '{Server}'", FormatUtilities.SanitizeForLog(conversion.Link.LinkPath), FormatUtilities.SanitizeForLog(server.DisplayName));
            }

            if (Response.HasStarted)
            {
                HttpContext.Abort();
                return new EmptyResult();
            }

            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Checks that a read comes from this server itself, with the link's secret, for a stream its user still holds.</summary>
    private IActionResult? MayRead(string linkId, string id, string? key, LinkConversions conversions, out LinkConversion? conversion)
    {
        ArgumentNullException.ThrowIfNull(conversions);
        conversion = null;
        if (!FromThisServer(HttpContext) || !_files.SecretMatches(linkId, key))
        {
            _logger.LogWarning("Refused a read of a converted stream from {Remote}: it is not this server, or the secret does not match", HttpContext.Connection.RemoteIpAddress);
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (conversions.Find(id) is not { } found || !string.Equals(found.Link.LinkId, linkId, StringComparison.OrdinalIgnoreCase))
        {
            return NotFound();
        }

        conversion = found;
        return _grants.Refresh(linkId, found.UserId) ? null : StatusCode(StatusCodes.Status403Forbidden);
    }
}
