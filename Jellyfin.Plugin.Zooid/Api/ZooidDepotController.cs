using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The depot routes a connection reads this server's pool cache through: what it holds, and a pool file by its File ID.
/// Only an accepted connection that is on is answered, and every pool file it reads counts against Monthly data and its stream limits here.
/// The holdings name only titles from the caller and from sources that vouch the caller is their connection.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Depot")]
[Produces(MediaTypeNames.Application.Json)]
public class ZooidDepotController : ControllerBase
{
    /// <summary>The most sources one holdings request may name, so the request line stays under the server's 8 KB limit.</summary>
    public const int MaxSources = 200;

    private readonly IPluginConfigurationManager _config;
    private readonly LinkCache _cache;
    private readonly PoolAllowance _allowance;
    private readonly LinkSessions _sessions;
    private readonly TimeProvider _time;
    private readonly SourceVouches _vouches;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidDepotController"/> class.
    /// </summary>
    /// <param name="config">Reads the bandwidth schedule.</param>
    /// <param name="cache">Gives the pool cache and its size.</param>
    /// <param name="allowance">Counts what pool serving moves against Monthly data.</param>
    /// <param name="sessions">Counts each read against the connection's stream limits here.</param>
    /// <param name="time">The clock, which marks when a pool file was read.</param>
    /// <param name="vouches">Asks each named source whether the caller is its connection.</param>
    public ZooidDepotController(IPluginConfigurationManager config, LinkCache cache, PoolAllowance allowance, LinkSessions sessions, TimeProvider time, SourceVouches vouches)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(allowance);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(vouches);
        _vouches = vouches;
        _config = config;
        _cache = cache;
        _allowance = allowance;
        _sessions = sessions;
        _time = time;
    }

    /// <summary>
    /// Answers what this server's pool cache holds: how much it may hold, and each title, with each file's source, item, and File ID.
    /// Titles and linkable titles are named only when their source is the caller, or a source the caller names that is a connection here
    /// and vouches over a signed call that the caller is its connection.
    /// </summary>
    /// <param name="sources">The server IDs of the caller's connections, joined by commas.</param>
    /// <param name="cancellationToken">Cancels asking the sources.</param>
    /// <returns>The holdings, 403 for a caller that is not an accepted connection, 404 with no pool cache, or 503 while its storage is offline.</returns>
    [HttpGet("Holdings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PoolHoldings>> Holdings([FromQuery] string? sources = null, CancellationToken cancellationToken = default)
    {
        if (Caller() is not { } caller)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_cache.Pool() is not { IsSetUp: true } pool)
        {
            return NotFound();
        }

        if (!pool.IsOnline())
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ReasonText.Of(TranslationKeys.PoolOffline));
        }

        var entries = pool.List();
        var linkable = pool.Linkable();
        var held = entries.Select(e => e.FromServerId).Concat(linkable.Select(PoolTitles.SourceOf)).ToHashSet(StringComparer.Ordinal);

        // The caller's list is only its claim, so each named source this pool holds from must vouch for the caller.
        var named = (sources ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(MaxSources)
            .Where(held.Contains);
        var shared = new HashSet<string>(await _vouches.VouchedAsync(caller.PeerId, named, cancellationToken).ConfigureAwait(false), StringComparer.Ordinal) { caller.PeerId };
        return new PoolHoldings
        {
            PoolBytes = _cache.PoolLimitBytes(),
            ReaderRating = caller.ReaderRating,
            UsedBytes = pool.UsedBytes(),
            Linkable = linkable.Where(id => shared.Contains(PoolTitles.SourceOf(id))).ToList(),
            Titles = entries
                .Where(e => shared.Contains(e.FromServerId))
                .GroupBy(e => e.TitleId, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new HeldTitle
                {
                    TitleId = g.Key,
                    Files = g.Select(e => new HeldFile { SourceServerId = e.FromServerId, SourceItemId = e.SourceItemId, FileId = e.FileId }).ToList()
                })
                .ToList()
        };
    }

    /// <summary>
    /// Serves a pool file to a connection for one of its viewers, with ranges and a validator. The read counts against
    /// Monthly data and against the stream limits this server sets for that connection.
    /// </summary>
    /// <param name="fileId">The file's File ID.</param>
    /// <param name="permit">The file's source's permit for the caller.</param>
    /// <param name="viewerId">The opaque ID the caller gives its viewer.</param>
    /// <returns>The file, 400 with no viewer, 403 for a caller that is not an accepted connection or has no permit from the file's source, 404 when the pool does not hold it, 429 at a stream limit, or 503 at Monthly data or while the pool's storage is offline.</returns>
    [ZooidStream]
    [HttpGet("File/{fileId}")]
    [HttpHead("File/{fileId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public IActionResult PoolFile([FromRoute] string fileId, [FromQuery] string? permit, [FromQuery] string? viewerId)
    {
        if (Caller() is not { } caller)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (string.IsNullOrEmpty(viewerId) || viewerId.Length > 256)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.PeerViewerRequired));
        }

        if (_cache.Pool() is not { } pool || !pool.IsOnline())
        {
            return _cache.Pool() is null ? NotFound() : StatusCode(StatusCodes.Status503ServiceUnavailable, ReasonText.Of(TranslationKeys.PoolOffline));
        }

        if (pool.PathFor(fileId) is not { } path || pool.List().FirstOrDefault(e => e.FileId == fileId) is not { } entry)
        {
            return NotFound();
        }

        // The file's source decides who may read it, so a holder serves only a caller the source gave a permit.
        var source = _config.Configuration.Servers.FirstOrDefault(s => string.Equals(s.PeerId, entry.FromServerId, StringComparison.Ordinal));
        if (!FilePermit.Check(permit, entry.FromServerId, source?.Identity?.SigningPublicKey, caller.PeerId, fileId, _time.GetUtcNow()))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (_allowance.Reached())
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ReasonText.Of(TranslationKeys.PoolMonthlyDataUsed));
        }

        // A HEAD reads no bytes, so it opens no stream and does not count as a read.
        if (!HttpMethods.IsHead(Request.Method))
        {
            var handle = _sessions.TryOpen(caller.Key, viewerId, StreamIdOf(fileId), caller.LinkMaxStreams);
            if (handle is null)
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ReasonText.Of(TranslationKeys.PoolStreamLimitReached));
            }

            HttpContext.Response.RegisterForDispose(handle);
            pool.Read(fileId, _time.GetUtcNow().UtcDateTime);
            HttpContext.Response.RegisterForDispose(new Reread(pool, fileId, _time));
        }

        var info = new FileInfo(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var speed = caller.GetLinkStreamSpeedBytes(_config.Configuration.IsInBandwidthSchedule());
        Stream body = speed > 0 ? new ThrottledReadStream(file, _sessions.SpeedFor(caller.Key, viewerId, false, speed)) : file;
        return new FileStreamResult(new MeteredReadStream(body, _allowance.Take), MediaBrowser.Model.Net.MimeTypes.GetMimeType(path) ?? "application/octet-stream")
        {
            EnableRangeProcessing = true,
            EntityTag = ZooidContentController.TagOf(info.Length, info.LastWriteTimeUtc),
            LastModified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
        };
    }

    /// <summary>
    /// Gives a File ID the item key a stream is counted under, the same for every read of one file.
    /// </summary>
    /// <param name="fileId">The File ID.</param>
    /// <returns>The key.</returns>
    public static Guid StreamIdOf(string fileId)
    {
        ArgumentNullException.ThrowIfNull(fileId);
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(fileId)).AsSpan(0, 16));
    }

    /// <summary>The calling connection's entry, when it is accepted and on.</summary>
    private SourceServer? Caller()
        => ZooidCaller.Entry(HttpContext) is { IsEnabled: true, Identity.Accepted: true } entry ? entry : null;

    /// <summary>Marks a pool file read again when its answer ends, so a long play keeps its title from being dropped.</summary>
    private sealed class Reread : IDisposable
    {
        private readonly PoolStore _pool;
        private readonly string _fileId;
        private readonly TimeProvider _time;

        public Reread(PoolStore pool, string fileId, TimeProvider time)
        {
            _pool = pool;
            _fileId = fileId;
            _time = time;
        }

        public void Dispose() => _pool.Read(_fileId, _time.GetUtcNow().UtcDateTime);
    }
}
