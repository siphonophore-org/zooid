using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes behind links, which stream this server's files to a linking server and list this server's own links.
/// </summary>
public partial class PeerController
{
    /// <summary>
    /// Streams one of this server's files to a linking server, with range support.
    /// The caller must be a connection allowed to link here, and the stream must pass this server's checks and limits for it.
    /// </summary>
    /// <param name="itemId">The item's ID on this server.</param>
    /// <param name="viewerId">The opaque ID the linking server gives its viewer, or empty for its media probe.</param>
    /// <param name="probe">Whether this is the linking server's media probe.</param>
    /// <param name="fill">Whether the linking server is filling its link cache, which is held to the speed limits and not counted as a stream.</param>
    /// <param name="policy">Decides whether the connection may stream the file.</param>
    /// <param name="sessions">Counts the open link streams against the limits.</param>
    /// <param name="statistics">Counts a stream that starts, for the Statistics page.</param>
    /// <param name="download">Whether the viewer is downloading the file, which also needs the Plays as user's download right.</param>
    /// <returns>The file, or 403 or 429 with the reason.</returns>
    [ZooidStream]
    [HttpGet("Stream/{itemId}")]
    [HttpHead("Stream/{itemId}")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public IActionResult Stream(
        [FromRoute] Guid itemId,
        [FromQuery] string? viewerId,
        [FromQuery] bool probe,
        [FromQuery] bool fill,
        [FromServices] LinkPolicy policy,
        [FromServices] LinkSessions sessions,
        [FromServices] Services.Database.SyncStatisticsStore? statistics = null,
        [FromQuery] bool download = false)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(sessions);
        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return refusal!;
        }

        var verdict = policy.Check(peer, itemId, viewerId, probe, watching: !fill, download: download);
        if (!verdict.Allowed || verdict.Item is null)
        {
            _logger.LogWarning("Refused a link stream to '{Server}': {Reason}", Siphonophore.Stolon.FormatUtilities.SanitizeForLog(peer.DisplayName), Siphonophore.Stolon.FormatUtilities.SanitizeForLog(ReasonText.English(verdict.Reason), 300));
            return StatusCode(StatusCodes.Status403Forbidden, verdict.Reason);
        }

        // A HEAD reads no bytes, so it takes no stream, counts no stream, and opens no cache download.
        var head = HttpMethods.IsHead(Request.Method);

        // A cache download is nobody watching, so it takes no stream from the limits.
        if (verdict.ViewerId is { } viewer && !fill && !head)
        {
            // The limits are checked again under the lock that opens the stream.
            var handle = sessions.TryOpen(peer.Key, viewer, verdict.Item.Id, peer.LinkMaxStreams, out var started);
            if (handle is null)
            {
                return StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.LinkSourceLimitReached));
            }

            if (started)
            {
                CountLinkStream(statistics, peer.Key);
            }

            HttpContext.Response.RegisterForDispose(handle);
        }

        // Cache downloads are uncounted, so only a few run at once for each server.
        if (fill && !head)
        {
            var filling = sessions.TryOpenFill(peer.Key);
            if (filling is null)
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ReasonText.Of(TranslationKeys.LinkFillsFull));
            }

            HttpContext.Response.RegisterForDispose(filling);
        }

        var mime = MediaBrowser.Model.Net.MimeTypes.GetMimeType(verdict.Item.Path);

        // A probe gets an allowance that reads media info but cannot copy the file.
        if (verdict.ViewerId is null && !fill)
        {
            var probed = verdict.Item.Id;
            if (!sessions.TakeProbe(peer.Key, probed, 0))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ReasonText.Of(TranslationKeys.LinkProbeSpent));
            }

            var probeFile = new FileStream(verdict.Item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return new FileStreamResult(new MeteredReadStream(probeFile, bytes => sessions.TakeProbe(peer.Key, probed, bytes)), mime)
            {
                EnableRangeProcessing = true,
                LastModified = System.IO.File.GetLastWriteTimeUtc(verdict.Item.Path)
            };
        }

        var speed = peer.GetLinkStreamSpeedBytes(_configManager.Configuration.IsInBandwidthSchedule());
        if (speed <= 0)
        {
            return PhysicalFile(verdict.Item.Path, mime, enableRangeProcessing: true);
        }

        var file = new FileStream(verdict.Item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return new FileStreamResult(new Siphonophore.Stolon.ThrottledReadStream(file, sessions.SpeedFor(peer.Key, verdict.ViewerId, fill, speed)), mime)
        {
            EnableRangeProcessing = true,
            LastModified = System.IO.File.GetLastWriteTimeUtc(verdict.Item.Path)
        };
    }

    /// <summary>
    /// Counts a link stream that just started toward today, for the Statistics page. A failure to count is logged and never fails the stream.
    /// </summary>
    private void CountLinkStream(Services.Database.SyncStatisticsStore? statistics, string serverKey)
    {
        try
        {
            statistics?.CountLinkStream(DateOnly.FromDateTime(DateTime.Now), serverKey);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "Could not count a link stream for the Statistics page");
        }
    }

    /// <summary>
    /// Answers whether a viewer on the linking server may stream one of this server's files, with the same checks as the stream.
    /// The file is named by its ID, or by its path when the caller looks for the same file to fall back to.
    /// </summary>
    /// <param name="request">The file, by ID or path, and the viewer to check for.</param>
    /// <param name="policy">Decides whether the connection may stream the file.</param>
    /// <param name="libraryManager">Finds a file by its path.</param>
    /// <param name="sessions">Tracks the link streams that are open, or null when none are kept.</param>
    /// <returns>Whether the stream is allowed, with the item's ID and size when it is, and how this server rates the caller.</returns>
    [HttpPost("Stream/Check")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<LinkStreamCheckResponse> CheckStream(
        [FromBody] LinkStreamCheckRequest request,
        [FromServices] LinkPolicy policy,
        [FromServices] ILibraryManager libraryManager,
        [FromServices] LinkSessions? sessions = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(libraryManager);
        var byPath = request is not null && string.IsNullOrEmpty(request.ItemId) && !string.IsNullOrWhiteSpace(request.Path);
        var itemId = Guid.Empty;
        if (request is null || (!byPath && !Guid.TryParse(request.ItemId, out itemId)) || request.Path?.Length > 4096)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerBodyItemOrPathRequired));
        }

        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return refusal!;
        }

        if (byPath)
        {
            var found = libraryManager.FindByPath(request.Path!, false);
            if (found is null)
            {
                return Ok(new LinkStreamCheckResponse { Allowed = false, Reason = ReasonText.Of(TranslationKeys.LinkFileNotHere), ReaderRating = peer.ReaderRating });
            }

            itemId = found.Id;
        }

        var verdict = policy.Check(peer, itemId, request.ViewerId, request.Probe, download: request.Download);
        if (!verdict.Allowed || verdict.Item is null)
        {
            return Ok(new LinkStreamCheckResponse { Allowed = false, Reason = verdict.Reason, ReaderRating = peer.ReaderRating });
        }

        long size = 0;
        try
        {
            size = new FileInfo(verdict.Item.Path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The stream reads the file itself, so an unreadable size is left out.
        }

        return Ok(new LinkStreamCheckResponse
        {
            Allowed = true,
            ItemId = verdict.Item.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture),
            Size = size,
            StreamsInUse = sessions?.CountForPeer(peer.Key) ?? 0,
            StreamLimit = Math.Max(0, peer.LinkMaxStreams),
            DownloadAllowed = request.Download,
            ReaderRating = peer.ReaderRating
        });
    }

    /// <summary>
    /// Receives playback of a link from the linking server, and shows it here as a session under the connection's Plays as user.
    /// </summary>
    /// <param name="report">What the linking server reports about the playback.</param>
    /// <param name="sessions">Applies the report.</param>
    /// <returns>204, or 403 with why the report was refused.</returns>
    [HttpPost("Playback")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Playback([FromBody] PeerPlaybackReport report, [FromServices] LinkPlaybackSessions sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (report is null || report.SessionKey?.Length > 256 || report.ClientType?.Length > 256 || report.ViewerId?.Length > 256)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerReportRequired));
        }

        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return refusal!;
        }

        var why = await sessions.ApplyAsync(
            peer,
            report,
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
            Request.Headers[Services.Queue.HintProtocol.VersionHeader].ToString()).ConfigureAwait(false);
        if (why is not null)
        {
            _logger.LogDebug("Ignored a playback report from '{Server}': {Reason}", Siphonophore.Stolon.FormatUtilities.SanitizeForLog(peer.DisplayName), Siphonophore.Stolon.FormatUtilities.SanitizeForLog(ReasonText.English(why), 300));
            return StatusCode(StatusCodes.Status403Forbidden, why);
        }

        return NoContent();
    }

    /// <summary>
    /// Passes a remote control command from the source's dashboard to a session here that is playing one of its links.
    /// </summary>
    /// <param name="request">The session and the command or message to send it.</param>
    /// <param name="sessionManager">Finds the session and sends it the command.</param>
    /// <param name="libraryManager">Finds the path of what the session is playing.</param>
    /// <param name="links">Finds the link at that path.</param>
    /// <param name="grants">Knows which server each viewer streams from.</param>
    /// <returns>204, or why the command was refused.</returns>
    [HttpPost("Control")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Control(
        [FromBody] PeerControlRequest request,
        [FromServices] MediaBrowser.Controller.Session.ISessionManager sessionManager,
        [FromServices] ILibraryManager libraryManager,
        [FromServices] ILinkRegistry links,
        [FromServices] LinkGrants grants)
    {
        ArgumentNullException.ThrowIfNull(sessionManager);
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(grants);
        if (request is null || string.IsNullOrWhiteSpace(request.SessionKey) || request.Text?.Length > 1024 || request.Header?.Length > 256)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerControlRequired));
        }

        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return refusal!;
        }

        var session = sessionManager.Sessions.FirstOrDefault(s => string.Equals(s.Id, request.SessionKey, StringComparison.Ordinal));
        var playing = session?.NowPlayingItem?.Id is { } nowId ? libraryManager.GetItemById(nowId)?.Path : null;
        // Only the server the viewer's play is reported to may control the session.
        if (session is null || playing is null || links.Find(playing) is not { } link
            || !string.Equals(LinkFallback.ReportedTo(link, grants.RouteFor(link.LinkId, session.UserId)).ServerKey, peer.Key, StringComparison.OrdinalIgnoreCase))
        {
            return NotFound(ReasonText.Of(TranslationKeys.LinkNoSession));
        }

        var aborted = HttpContext.RequestAborted;
        if (!string.IsNullOrEmpty(request.Command))
        {
            if (!Enum.TryParse<MediaBrowser.Model.Session.PlaystateCommand>(request.Command, true, out var command))
            {
                return BadRequest(ReasonText.Of(TranslationKeys.PeerUnknownCommand));
            }

            await sessionManager.SendPlaystateCommand(null!, session.Id, new MediaBrowser.Model.Session.PlaystateRequest { Command = command, SeekPositionTicks = request.SeekPositionTicks }, aborted).ConfigureAwait(false);
        }
        else if (!string.IsNullOrEmpty(request.Text))
        {
            await sessionManager.SendMessageCommand(null!, session.Id, new MediaBrowser.Model.Session.MessageCommand { Header = string.IsNullOrWhiteSpace(request.Header) ? peer.DisplayName : $"{peer.DisplayName}: {request.Header}", Text = request.Text, TimeoutMs = request.TimeoutMs }, aborted).ConfigureAwait(false);
        }

        _logger.LogDebug("Passed a remote control command from '{Server}' to a viewer of {Path}", Siphonophore.Stolon.FormatUtilities.SanitizeForLog(peer.DisplayName), Siphonophore.Stolon.FormatUtilities.SanitizeForLog(playing));
        return NoContent();
    }

    /// <summary>
    /// Answers for files the linking server holds links to, with whether each is still here, its size, and its media info when asked.
    /// The linking server checks its links against this on every Content run.
    /// </summary>
    /// <param name="request">The item IDs to describe, and whether to include media info.</param>
    /// <param name="libraryManager">Finds each item.</param>
    /// <param name="userManager">Finds the connection's Plays as user.</param>
    /// <param name="mediaSources">Reads an item's streams and attachments.</param>
    /// <param name="chapters">Reads an item's chapters.</param>
    /// <param name="trickplay">Reads an item's trickplay sets.</param>
    /// <returns>One answer per item.</returns>
    [HttpPost("Links/Describe")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PeerLinkDescribeResponse>> DescribeLinks(
        [FromBody] PeerLinkDescribeRequest request,
        [FromServices] ILibraryManager libraryManager,
        [FromServices] IUserManager userManager,
        [FromServices] IMediaSourceManager mediaSources,
        [FromServices] MediaBrowser.Controller.Chapters.IChapterManager chapters,
        [FromServices] MediaBrowser.Controller.Trickplay.ITrickplayManager trickplay)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(mediaSources);
        ArgumentNullException.ThrowIfNull(chapters);
        ArgumentNullException.ThrowIfNull(trickplay);
        if (request?.ItemIds is null || request.ItemIds.Count > PeerLinkDescribeRequest.MaxItems)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerTooManyItems, PeerLinkDescribeRequest.MaxItems));
        }

        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return refusal!;
        }

        if (!peer.OffersLinks)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.LinkNotAllowedFor, peer.DisplayName));
        }

        var mayRead = ZooidCaller.ReadRule(HttpContext);
        var response = new PeerLinkDescribeResponse();
        foreach (var requestedId in request.ItemIds)
        {
            var answer = new PeerLinkDescription { ItemId = requestedId };
            response.Items.Add(answer);
            var item = Guid.TryParse(requestedId, out var itemId) ? libraryManager.GetItemById(itemId) : null;
            if (item is null || item is Folder || string.IsNullOrEmpty(item.Path) || !mayRead(item))
            {
                answer.Reason = ReasonText.Of(TranslationKeys.LinkFileGoneFromSource);
                continue;
            }

            if (item.Path.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase))
            {
                answer.Reason = ReasonText.Of(TranslationKeys.LinkIsLinkOnSource);
                continue;
            }

            try
            {
                var file = new FileInfo(item.Path);
                if (!file.Exists)
                {
                    answer.Reason = ReasonText.Of(TranslationKeys.LinkFileGoneFromSource);
                    continue;
                }

                answer.Size = file.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                answer.Reason = PeerLinkDescription.Unreadable;
                continue;
            }

            answer.Exists = true;
            if (!request.Details)
            {
                continue;
            }

            answer.HasDetails = true;
            answer.RunTimeTicks = item.RunTimeTicks;
            answer.Container = item.Container;
            answer.TotalBitrate = item.TotalBitrate;
            answer.Streams = mediaSources.GetMediaStreams(item.Id).Where(stream => !stream.IsExternal).ToList();
            answer.Attachments = mediaSources.GetMediaAttachments(item.Id).ToList();
            answer.Chapters = chapters.GetChapters(item.Id)
                .Select(chapter => new PeerChapter
                {
                    StartPositionTicks = chapter.StartPositionTicks,
                    Name = chapter.Name,
                    HasImage = !string.IsNullOrEmpty(chapter.ImagePath) && System.IO.File.Exists(chapter.ImagePath)
                })
                .ToList();
            answer.Trickplay = (await trickplay.GetTrickplayResolutions(item.Id).ConfigureAwait(false))
                .Values
                .Select(info => new PeerTrickplay
                {
                    Width = info.Width,
                    Height = info.Height,
                    TileWidth = info.TileWidth,
                    TileHeight = info.TileHeight,
                    ThumbnailCount = info.ThumbnailCount,
                    Interval = info.Interval,
                    Bandwidth = info.Bandwidth
                })
                .ToList();
        }

        return Ok(response);
    }

    /// <summary>
    /// Sends a chapter image or trickplay tile this server made for a file the caller links to, since Jellyfin makes neither for a link.
    /// </summary>
    /// <param name="itemId">The item's ID on this server.</param>
    /// <param name="kind">The kind of image, Chapter or Trickplay.</param>
    /// <param name="index">The index of the chapter or the tile.</param>
    /// <param name="width">The width of the trickplay set the tile belongs to.</param>
    /// <param name="libraryManager">Finds the item and its library options.</param>
    /// <param name="userManager">Finds the connection's Plays as user.</param>
    /// <param name="chapters">Reads an item's chapters.</param>
    /// <param name="trickplay">Finds a trickplay tile.</param>
    /// <returns>The image, or 404 when there is none.</returns>
    [ZooidStream]
    [HttpGet("Links/{itemId}/Images/{kind}/{index}")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> LinkImage(
        [FromRoute] Guid itemId,
        [FromRoute] string kind,
        [FromRoute] int index,
        [FromQuery] int width,
        [FromServices] ILibraryManager libraryManager,
        [FromServices] IUserManager userManager,
        [FromServices] MediaBrowser.Controller.Chapters.IChapterManager chapters,
        [FromServices] MediaBrowser.Controller.Trickplay.ITrickplayManager trickplay)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(chapters);
        ArgumentNullException.ThrowIfNull(trickplay);
        var (peer, refusal) = Caller();
        if (peer is null)
        {
            return refusal!;
        }

        if (!peer.OffersLinks)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.LinkNotAllowedFor, peer.DisplayName));
        }

        var item = libraryManager.GetItemById(itemId);
        if (item is null || index < 0 || !ZooidCaller.ReadRule(HttpContext)(item))
        {
            return NotFound();
        }

        // A link's images came from another server, so they are not handed on.
        if (item.Path?.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase) == true)
        {
            return NotFound();
        }

        string? path = null;
        if (string.Equals(kind, "Chapter", StringComparison.OrdinalIgnoreCase))
        {
            path = chapters.GetChapters(item.Id).ElementAtOrDefault(index)?.ImagePath;
        }
        else if (string.Equals(kind, "Trickplay", StringComparison.OrdinalIgnoreCase))
        {
            path = await trickplay.GetTrickplayTilePathAsync(item, width, index, libraryManager.GetLibraryOptions(item).SaveTrickplayWithMedia).ConfigureAwait(false);
        }

        return !string.IsNullOrEmpty(path) && System.IO.File.Exists(path) ? PhysicalFile(path, "image/jpeg") : NotFound();
    }

    /// <summary>
    /// Lists this server's links, each with the path its copy would have, so a peer matches a link by the file it stands in for.
    /// </summary>
    /// <param name="table">Reads the Content sync table.</param>
    /// <param name="userManager">Finds the connection's Plays as user.</param>
    /// <param name="libraryManager">Finds the item behind each row, to check the Plays as user may see it.</param>
    /// <returns>The links, or 503 when the table cannot be read.</returns>
    [HttpGet("Links")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PeerLinksResponse> Links([FromServices] ContentSyncTableManager table, [FromServices] IUserManager userManager, [FromServices] ILibraryManager libraryManager)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(userManager);
        ArgumentNullException.ThrowIfNull(libraryManager);

        var mayRead = ZooidCaller.ReadRule(HttpContext);

        // An empty list would tell the peer every .strm here is a file.
        if (table.TryGetLinks() is not { } rows)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ReasonText.Of(TranslationKeys.LinkLinksUnread));
        }

        var links = rows
            .Where(row => (Guid.TryParse(row.LocalItemId, out var localId) ? libraryManager.GetItemById(localId) : libraryManager.FindByPath(row.LocalPath!, false)) is { } local && mayRead(local))
            .Select(row => LinkPaths.CopiedPathOf(row) is { } copied ? new PeerLink { LinkPath = row.LocalPath!, CopiedPath = copied } : null)
            .OfType<PeerLink>()
            .ToList();
        return Ok(new PeerLinksResponse { Links = links });
    }

    /// <summary>
    /// Lists the IDs of media files that left this server's library since a time, since Jellyfin only answers what was added or changed.
    /// An ID names nothing to a caller that did not already hold the item.
    /// </summary>
    /// <param name="since">The time to answer from, in UTC.</param>
    /// <param name="removed">Holds the record of removed items.</param>
    /// <returns>The ids removed since, and how far back the record reaches.</returns>
    [HttpGet("Changes")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<PeerChangesResponse> Changes([FromQuery] DateTime? since, [FromServices] RemovedItemsStore removed, [FromServices] ILibraryManager libraryManager)
    {
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(libraryManager);
        if (since is not { } from)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerSinceRequired));
        }

        from = from.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(from, DateTimeKind.Utc) : from.ToUniversalTime();
        var roots = OfferedRoots(libraryManager);
        var (covered, ids) = removed.Since(from, DateTime.UtcNow, path => path is not null && roots.Any(root => path.StartsWith(root, StringComparison.OrdinalIgnoreCase)));
        return Ok(new PeerChangesResponse { CoveredFrom = covered, TooOld = from < covered, RemovedItemIds = ids.ToList() });
    }

    /// <summary>
    /// Lists the copies this server downloaded from other servers, each with its origin, so a peer can tell them from this server's own files.
    /// </summary>
    /// <param name="table">Reads the Content sync table.</param>
    /// <param name="userManager">Finds the connection's Plays as user.</param>
    /// <param name="libraryManager">Finds the item behind each row, to check the Plays as user may see it.</param>
    /// <returns>The copies, or 503 when the table cannot be read.</returns>
    [HttpGet("Copies")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PeerCopiesResponse> Copies([FromServices] ContentSyncTableManager table, [FromServices] IUserManager userManager, [FromServices] ILibraryManager libraryManager)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(userManager);
        ArgumentNullException.ThrowIfNull(libraryManager);

        var mayRead = ZooidCaller.ReadRule(HttpContext);

        // An empty list would tell the peer every file here is this server's own.
        if (table.TryGetCopiesWithOrigin() is not { } rows)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ReasonText.Of(TranslationKeys.LinkCopiesUnread));
        }

        var copies = rows
            .Where(row => (Guid.TryParse(row.LocalItemId, out var localId) ? libraryManager.GetItemById(localId) : libraryManager.FindByPath(row.LocalPath!, false)) is { } local && mayRead(local))
            .Select(row => new PeerCopy { Path = row.LocalPath!, OriginServerId = row.OriginServerId! })
            .ToList();

        // A removed copy has no item to check, so a caller hears it only with no Plays as user, and only inside a library offered to it.
        if (ZooidCaller.PlaysAs(HttpContext) is null && HttpContext.RequestServices.GetService(typeof(RemovedItemsStore)) is RemovedItemsStore removedItems)
        {
            var roots = OfferedRoots(libraryManager);
            var listed = new System.Collections.Generic.HashSet<string>(copies.Select(copy => copy.Path), StringComparer.OrdinalIgnoreCase);
            copies.AddRange(removedItems.CopiesSince(DateTime.UtcNow.AddDays(-1))
                .Where(removed => roots.Any(root => removed.Key.StartsWith(root, StringComparison.OrdinalIgnoreCase)) && listed.Add(removed.Key))
                .Select(removed => new PeerCopy { Path = removed.Key, OriginServerId = removed.Value }));
        }

        return Ok(new PeerCopiesResponse { Copies = copies });
    }

    // The folders of the libraries offered to the caller, each ending in a separator, so a path is inside one only when it starts with it.
    private System.Collections.Generic.List<string> OfferedRoots(ILibraryManager libraryManager)
    {
        var offered = ZooidCaller.Entry(HttpContext)!.OfferedLibraryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return libraryManager.GetVirtualFolders()
            .Where(folder => offered.Contains(folder.ItemId))
            .SelectMany(folder => folder.Locations ?? Array.Empty<string>())
            .Select(location => location.TrimEnd('/', '\\') + Path.DirectorySeparatorChar)
            .ToList();
    }
}
