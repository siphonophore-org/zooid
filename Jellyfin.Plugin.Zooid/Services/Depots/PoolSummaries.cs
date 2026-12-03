using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>Reads the pool cache's state for the Storage page and for this server's manager.</summary>
public static class PoolSummaries
{
    /// <summary>Reads whether the pool cache is on and online, its use and share, and this month's data.</summary>
    /// <param name="cache">Gives the pool cache and its share of Cache size.</param>
    /// <param name="allowance">Counts this month's data.</param>
    /// <returns>The pool cache's state.</returns>
    public static PoolSummary Of(LinkCache cache, PoolAllowance allowance)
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
}
