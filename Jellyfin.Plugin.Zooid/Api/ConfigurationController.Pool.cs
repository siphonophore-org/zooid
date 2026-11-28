using System;
using System.Linq;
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
}
