using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.History;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes of the History tool.
/// </summary>
public partial class ConfigurationController
{
    /// <summary>
    /// Lists a page of synced files, the newest first.
    /// </summary>
    /// <param name="store">Holds the synced files.</param>
    /// <param name="users">Names the users here.</param>
    /// <param name="search">Text to find in the titles, or null.</param>
    /// <param name="status">The ID of the user here to list, or null for all.</param>
    /// <param name="skip">How many to pass over.</param>
    /// <param name="take">The most to list, clamped to 200.</param>
    /// <returns>The page.</returns>
    [HttpGet("Sync/History/Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PagedResult<HistoryItemDto>> GetHistoryItems(
        [FromServices] HistoryStore store,
        [FromServices] IUserManager users,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(users);
        var page = new PagedQuery { Skip = skip, Take = take }.Clamp();
        var (items, total) = store.Page(search, Guid.TryParse(status, out var userId) ? userId : null, page.Skip, page.Take);
        var servers = _configManager.Configuration.Servers.ToDictionary(s => s.Key, StringComparer.Ordinal);
        return Ok(new PagedResult<HistoryItemDto>(
            items.Select(i =>
            {
                var server = servers.GetValueOrDefault(i.Key.ServerKey);
                return new HistoryItemDto
                {
                    ItemId = i.LocalItemId.ToString("N", CultureInfo.InvariantCulture),
                    Name = i.Name,
                    UserName = users.GetUserById(i.Key.LocalUserId)?.Username ?? string.Empty,
                    SourceUserName = server?.HistoryMatches.Find(m => HistorySync.KeyOf(server, m) == i.Key)?.SourceUserName ?? string.Empty,
                    ServerName = server?.DisplayName ?? string.Empty,
                    Played = i.State.Played,
                    PlayCount = i.State.PlayCount,
                    PositionTicks = i.State.PositionTicks,
                    LastPlayed = i.State.LastPlayed,
                    Favorite = i.State.Favorite,
                    SyncedAt = i.SyncedAt
                };
            }).ToList(),
            total,
            page.Skip,
            page.Take));
    }

    /// <summary>
    /// Counts the synced files and lists the matches with what is wrong with each.
    /// </summary>
    /// <param name="store">Holds the synced files.</param>
    /// <param name="sync">Knows which matches failed.</param>
    /// <param name="users">Names the users here.</param>
    /// <returns>The counts and matches.</returns>
    [HttpGet("Sync/History/Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<HistoryStatusResponse> GetHistoryStatus([FromServices] HistoryStore store, [FromServices] HistorySync sync, [FromServices] IUserManager users)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(users);
        var counts = store.Counts();
        var matches = _configManager.Configuration.Servers.SelectMany(s => s.HistoryMatches.Select(m => new HistoryMatchDto
        {
            ServerId = s.PeerId,
            ServerName = s.DisplayName,
            SourceUserName = m.SourceUserName,
            UserName = users.GetUserById(Guid.Parse(m.LocalUserId))?.Username ?? string.Empty,
            Problem = s.Mode != ServerMode.Sync ? Text(TranslationKeys.HistoryNeedsSyncHere) : s.Syncs ? sync.ProblemOf(HistorySync.KeyOf(s, m)) : null
        })).ToList();
        // A match on a connection that is not set to Sync waits by choice, so it says why and is not counted as failed.
        var failed = _configManager.Configuration.Servers.Where(s => s.Syncs).Sum(s => s.HistoryMatches.Count(m => sync.ProblemOf(HistorySync.KeyOf(s, m)) is not null));
        return Ok(new HistoryStatusResponse
        {
            Synced = counts.Total,
            Watched = counts.Watched,
            InProgress = counts.InProgress,
            Errored = failed,
            LastSyncTime = _configManager.Configuration.LastHistorySyncTime,
            Matches = matches,
            Days = store.Days(DateTime.UtcNow, 14).Select(count => new HistoryDay(count)).ToList()
        });
    }

    /// <summary>
    /// Lists the users a connection offers this server for history.
    /// </summary>
    /// <param name="serverId">The connection's server ID.</param>
    /// <param name="clients">Builds a client for the connection.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The users, 404 when there is no such connection, or 502 when it did not answer.</returns>
    [HttpGet("Sync/History/Users/{serverId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<List<HistoryUser>>> GetHistoryUsers([FromRoute] string serverId, [FromServices] ISourceServerClientFactory clients, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clients);
        if (_configManager.Configuration.Servers.Find(s => s.PeerId == serverId) is not { IsConfigured: true } server)
        {
            return NotFound();
        }

        try
        {
            using var client = clients.Create(server);
            return Ok(await client.GetHistoryUsersAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException || ex.IsUnreachable(cancellationToken))
        {
            _logger.LogWarning(ex, "Could not read the users '{Server}' offers for history", SanitizeForLog(server.DisplayName));
            return StatusCode(StatusCodes.Status502BadGateway, Text(TranslationKeys.ErrorLoadHistoryUsers));
        }
    }
}
