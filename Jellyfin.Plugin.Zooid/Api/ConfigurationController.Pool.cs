using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The Storage tool's routes for the pool cache: its use beside the link cache, and the titles it holds and why.
/// </summary>
public partial class ConfigurationController
{
    /// <summary>Reports the pool cache's state: whether it is on and online, its use and share, and this month's data.</summary>
    /// <param name="cache">Gives the pool cache and its share of Cache size.</param>
    /// <param name="allowance">Counts this month's data.</param>
    /// <returns>The pool cache's state.</returns>
    [HttpGet("PoolCache")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PoolSummary> GetPoolCache([FromServices] LinkCache cache, [FromServices] PoolAllowance allowance)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(allowance);
        var pool = cache.Pool();
        var entries = pool?.List() ?? Array.Empty<PoolEntry>();
        return new PoolSummary
        {
            Enabled = pool is not null,
            SetUp = pool?.IsSetUp == true,
            Online = pool?.IsOnline() == true,
            UsedBytes = entries.Sum(e => e.Size),
            LimitBytes = cache.PoolLimitBytes(),
            Titles = entries.Select(e => e.TitleId).Distinct(StringComparer.Ordinal).Count(),
            MonthUsedBytes = allowance.UsedBytes(),
            MonthLimitBytes = allowance.LimitBytes
        };
    }

    /// <summary>Lists a page of the titles the pool cache holds, best scored first, with why each is held.</summary>
    /// <param name="cache">Gives the pool cache.</param>
    /// <param name="search">Narrows the list to titles whose name matches, when given.</param>
    /// <param name="filter">Narrows the list to one reason, New, Watching, or Random, when given.</param>
    /// <param name="skip">How many titles to pass over before the page starts.</param>
    /// <param name="take">The most titles the page holds, clamped to 200.</param>
    /// <returns>A page of titles with the total count.</returns>
    [HttpGet("PoolCache/Titles")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PagedResult<PoolTitleRow>> GetPoolTitles(
        [FromServices] LinkCache cache,
        [FromQuery] string? search = null,
        [FromQuery] string? filter = null,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        ArgumentNullException.ThrowIfNull(cache);
        take = Math.Clamp(take, 1, 200);
        skip = Math.Max(0, skip);
        PoolReason? reason = Enum.TryParse<PoolReason>(filter, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
        var config = _configManager.Configuration;
        var rows = (cache.Pool()?.List() ?? Array.Empty<PoolEntry>())
            .GroupBy(e => e.TitleId, StringComparer.Ordinal)
            .Select(g => PoolTitleRow.Of(g.Key, g.ToList(), config.Servers.FirstOrDefault(s => s.PeerId == g.First().FromServerId)?.DisplayName))
            .Where(r => reason is null || r.Reason == reason)
            .Where(r => string.IsNullOrWhiteSpace(search) || r.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new PagedResult<PoolTitleRow>(rows.Skip(skip).Take(take).ToList(), rows.Count, skip, take);
    }

    /// <summary>
    /// Lists the pool space of this server and of each connection, as each last answered its holdings, so the Storage
    /// page shows the room every holder has. This server comes first, then the connections in rank order.
    /// </summary>
    /// <param name="cache">Gives this server's pool cache and its share of Cache size.</param>
    /// <param name="holdings">Keeps what each connection last answered.</param>
    /// <param name="identity">Gives this server's ID.</param>
    /// <param name="host">Gives this server's name.</param>
    /// <param name="skip">How many rows to pass over before the page starts.</param>
    /// <param name="take">The most rows the page holds, clamped to 200.</param>
    /// <returns>A page of servers with the total count.</returns>
    [HttpGet("PoolCache/Space")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PagedResult<PoolSpaceRow>> GetPoolSpace(
        [FromServices] LinkCache cache,
        [FromServices] HoldingsBook holdings,
        [FromServices] Services.Connections.IdentityStore identity,
        [FromServices] MediaBrowser.Controller.IServerApplicationHost host,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(holdings);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(host);
        take = Math.Clamp(take, 1, 200);
        skip = Math.Max(0, skip);
        var config = _configManager.Configuration;
        var pool = cache.Pool();
        var rows = new List<PoolSpaceRow>
        {
            new()
            {
                ServerId = identity.ServerId(),
                Name = host.FriendlyName,
                IsThisServer = true,
                IsDepot = config.Role == ServerRole.Depot,
                HasPool = pool is not null,
                UsedBytes = pool?.List().Sum(e => e.Size) ?? 0,
                PoolBytes = cache.PoolLimitBytes()
            }
        };
        var known = holdings.All();
        foreach (var server in config.Servers.Where(s => s is { IsEnabled: true, IsConfigured: true } && s.PeerId.Length > 0))
        {
            var answered = known.TryGetValue(server.PeerId, out var held) ? held : null;
            rows.Add(new PoolSpaceRow
            {
                ServerId = server.PeerId,
                Name = server.DisplayName,
                IsDepot = server.Identity?.Role == ServerRole.Depot,
                HasPool = answered is not null,
                UsedBytes = answered?.UsedBytes ?? 0,
                PoolBytes = answered?.PoolBytes ?? 0
            });
        }

        return new PagedResult<PoolSpaceRow>(rows.Skip(skip).Take(take).ToList(), rows.Count, skip, take);
    }
}
