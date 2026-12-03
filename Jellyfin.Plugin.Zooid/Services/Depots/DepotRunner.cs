using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Links;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Runs the pool cache for one Fill pool cache run. It reads every connection's holdings, and on a holder plans the spread
/// across every known depot, this server included, the same way each of them does, then acts on this server's own part:
/// drops first, then fills, best title first, up to Files per run and Size per run.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class DepotRunner : IDisposable
{
    /// <summary>How recently a pool file was read for its title to count as playing, which keeps it from being dropped.</summary>
    public static readonly TimeSpan PlayingWindow = TimeSpan.FromMinutes(10);

    private readonly IPluginConfigurationManager _config;
    private readonly ContentSyncTableManager _content;
    private readonly ISourceServerClientFactory _clients;
    private readonly LinkCache _cache;
    private readonly HoldingsBook _holdings;
    private readonly PoolFiller _filler;
    private readonly IdentityStore _identity;
    private readonly TimeProvider _time;
    private readonly ILogger<DepotRunner> _logger;
    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="DepotRunner"/> class.
    /// </summary>
    /// <param name="config">Reads the pool settings and saves the pool's marker.</param>
    /// <param name="content">Reads this server's link rows.</param>
    /// <param name="clients">Builds a client for each source, to ask its plays.</param>
    /// <param name="cache">Gives the pool cache and its share of Cache size.</param>
    /// <param name="holdings">Reads and keeps every connection's holdings.</param>
    /// <param name="filler">Fills one file into the pool.</param>
    /// <param name="identity">Gives this server's ID.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public DepotRunner(
        IPluginConfigurationManager config,
        ContentSyncTableManager content,
        ISourceServerClientFactory clients,
        LinkCache cache,
        HoldingsBook holdings,
        PoolFiller filler,
        IdentityStore identity,
        TimeProvider time,
        ILogger<DepotRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(holdings);
        ArgumentNullException.ThrowIfNull(filler);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _content = content;
        _clients = clients;
        _cache = cache;
        _holdings = holdings;
        _filler = filler;
        _identity = identity;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc />
    public void Dispose() => _running.Dispose();

    /// <summary>
    /// Reads every connection's holdings, so a play can find a holder without asking. While a Fill pool cache run
    /// holds the pool it reads nothing, since that run read them at its start, so Sync content never waits on a fill.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether the holdings were read.</returns>
    public async Task<bool> RefreshHoldingsAsync(CancellationToken cancellationToken)
    {
        if (!await _running.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogDebug("Skipped reading pool holdings, since a Fill pool cache run read them at its start");
            return false;
        }

        try
        {
            await _holdings.RefreshAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>
    /// Reads the holdings, then plans and acts on this server's pool when it is a holder and its pool is online.
    /// </summary>
    /// <param name="progress">Receives how far the run is, from 0 to 100.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>A task that ends when the run is done.</returns>
    public async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunLockedAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _running.Release();
        }
    }

    private async Task RunLockedAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _holdings.RefreshAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(10);
        if (Ready() is not { } pool)
        {
            return;
        }

        pool.Tidy();
        var now = _time.GetUtcNow().UtcDateTime;
        var links = _content.GetLinks();
        var plays = await PlaysAsync(links, cancellationToken).ConfigureAwait(false);
        var candidates = PoolTitles.Build(links, _config.Configuration, row => plays.TryGetValue((row.ServerKey ?? string.Empty) + "|" + row.SourceItemId, out var count) ? count : 0, now);
        progress.Report(20);

        var me = _identity.ServerId();
        pool.SetLinkable(candidates.Select(c => c.Plan.TitleId));
        var plan = DepotPlanner.Plan(candidates.Select(c => c.Plan).ToList(), Depots(me, pool, now), _config.Configuration.HoldersPerTitle, now);
        var byId = candidates.ToDictionary(c => c.Plan.TitleId, StringComparer.Ordinal);
        pool.Rate(candidates.ToDictionary(c => c.Plan.TitleId, c => Rated(c.Plan, now), StringComparer.Ordinal));

        // A swap's outgoing title stays until its own title is about to fill, so a run that stops early keeps it.
        var swapOuts = (plan.SwapOuts ?? Array.Empty<(string DepotId, string OutTitleId, string InTitleId)>())
            .Where(s => s.DepotId == me)
            .GroupBy(s => s.InTitleId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().OutTitleId, StringComparer.Ordinal);
        var deferred = swapOuts.Values.ToHashSet(StringComparer.Ordinal);
        var dropped = 0;
        foreach (var (_, titleId) in plan.Drops.Where(d => d.DepotId == me && !deferred.Contains(d.TitleId)))
        {
            dropped += pool.RemoveTitle(titleId) > 0 ? 1 : 0;
        }

        // A title with a part file Monthly data cut short goes first, so it picks up before new data goes elsewhere.
        // Then fills come best first, then titles already held that lost a file, so a held title is whole again.
        var dropIds = plan.Drops.Where(d => d.DepotId == me).Select(d => d.TitleId).ToHashSet(StringComparer.Ordinal);
        var keptIds = pool.KeptParts().Select(k => k.TitleId).ToHashSet(StringComparer.Ordinal);
        var targets = plan.Fills.Where(f => f.DepotId == me).Select(f => f.TitleId)
            .Concat(pool.List().Select(e => e.TitleId).Distinct(StringComparer.Ordinal).Where(byId.ContainsKey))
            .Where(id => !dropIds.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => keptIds.Contains(id) ? 0 : 1)
            .ToList();
        pool.DropKeptPartsExcept(targets.ToHashSet(StringComparer.Ordinal));
        var swaps = plan.Swaps.Where(s => s.DepotId == me).Select(s => s.TitleId).ToHashSet(StringComparer.Ordinal);

        var filled = 0;
        var budget = new PoolRunBudget(_config.Configuration.PoolFilesPerRun, _config.Configuration.PoolGbPerRun);
        for (var i = 0; i < targets.Count; i++)
        {
            var candidate = byId[targets[i]];
            PoolFill ended;
            if (swapOuts.TryGetValue(candidate.Plan.TitleId, out var outgoing) && NextSize(pool, candidate) is { } next && !budget.Allows(next))
            {
                ended = PoolFill.RunLimitReached;
            }
            else
            {
                if (outgoing is not null)
                {
                    dropped += pool.RemoveTitle(outgoing) > 0 ? 1 : 0;
                }

                ended = await FillTitleAsync(pool, candidate, budget, now, cancellationToken).ConfigureAwait(false);
            }

            if (ended == PoolFill.Filled)
            {
                filled++;
                if (swaps.Contains(candidate.Plan.TitleId))
                {
                    pool.NoteSwap(candidate.Plan.IsSeries, now);
                }
            }

            progress.Report(20 + (80.0 * (i + 1) / targets.Count));
            if (ended == PoolFill.DataReached)
            {
                _logger.LogInformation("Monthly data is used up, so pool fills wait until the 1st and then pick up where they stopped");
                break;
            }

            if (ended == PoolFill.RunLimitReached)
            {
                _logger.LogInformation("This run filled {Files} files ({Size}), as much as Files per run and Size per run allow, so the next run goes on", budget.Files, FormatUtilities.FormatBytes(budget.Bytes));
                break;
            }
        }

        if (filled > 0 || dropped > 0)
        {
            _logger.LogInformation("Filled {Filled} and dropped {Dropped} titles in the pool cache, {Files} files ({Size}) in all", filled, dropped, budget.Files, FormatUtilities.FormatBytes(budget.Bytes));
        }
    }

    /// <summary>
    /// Gives the pool when this server is a holder, setting it up the first time, or null when there is nothing to do.
    /// </summary>
    private PoolStore? Ready()
    {
        var config = _config.Configuration;
        if (!config.IsHolder || _cache.Pool() is not { } pool)
        {
            return null;
        }

        if (config.PoolMarker.Length == 0)
        {
            var marker = pool.SetUp();
            lock (ConfigurationSaveLock.Sync)
            {
                config.PoolMarker = marker;
                _config.SaveConfiguration();
            }

            pool = _cache.Pool();
        }

        if (pool is null || !pool.IsOnline())
        {
            _logger.LogWarning("The pool cache's storage is offline at {Root}, so nothing is filled or dropped until its drive is back", pool?.Root);
            return null;
        }

        return pool;
    }

    /// <summary>
    /// Builds every known depot for the planner: this server, and every connection that is a Depot or answered with a pool.
    /// </summary>
    private List<PlanDepot> Depots(string me, PoolStore pool, DateTime now)
    {
        var held = pool.List();
        var (film, series) = pool.SwapTimes();
        var depots = new List<PlanDepot>
        {
            new(
                me,
                _cache.PoolLimitBytes(),
                held.Select(e => e.TitleId).ToHashSet(StringComparer.Ordinal),
                held.Where(e => e.LastReadUtc is { } read && now - read < PlayingWindow).Select(e => e.TitleId).ToHashSet(StringComparer.Ordinal),
                film,
                series,
                pool.Linkable().ToHashSet(StringComparer.Ordinal),
                pool.UsedBytes())
        };

        var all = _holdings.All();
        foreach (var server in _config.Configuration.Servers.Where(s => s is { IsEnabled: true, IsConfigured: true } && s.PeerId.Length > 0 && s.PeerId != me))
        {
            var answered = all.TryGetValue(server.PeerId, out var holdings);
            if (!answered && server.Identity?.Role != ServerRole.Depot)
            {
                continue;
            }

            depots.Add(new PlanDepot(
                server.PeerId,
                holdings?.PoolBytes ?? 0,
                (holdings?.Titles ?? new List<HeldTitle>()).Select(t => t.TitleId).ToHashSet(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal),
                null,
                null,
                (holdings?.Linkable ?? new List<string>()).ToHashSet(StringComparer.Ordinal),
                holdings?.UsedBytes ?? 0));
        }

        return depots;
    }

    /// <summary>The size of the first file of a title the pool lacks, or null when it holds them all.</summary>
    private long? NextSize(PoolStore pool, PoolCandidate candidate)
        => _config.Configuration.FindServer(candidate.ServerKey) is { } server
            ? candidate.Rows.Where(r => !PoolFiller.Holds(pool, server, r)).Select(r => (long?)r.SourceSize).FirstOrDefault()
            : null;

    /// <summary>Fills every file of a title the pool lacks while the run's budget allows, and says how the title ended.</summary>
    private async Task<PoolFill> FillTitleAsync(PoolStore pool, PoolCandidate candidate, PoolRunBudget budget, DateTime now, CancellationToken cancellationToken)
    {
        if (_config.Configuration.FindServer(candidate.ServerKey) is not { } server)
        {
            return PoolFill.Failed;
        }

        var (score, reason) = Rated(candidate.Plan, now);
        var filled = false;
        PoolFill? cut = null;
        foreach (var row in candidate.Rows)
        {
            if (!PoolFiller.Holds(pool, server, row) && !budget.Allows(row.SourceSize))
            {
                return PoolFill.RunLimitReached;
            }

            var ended = await _filler.FillAsync(pool, server, row, (candidate.Plan.TitleId, score, reason), cancellationToken).ConfigureAwait(false);
            if (ended is PoolFill.DataReached or PoolFill.NoRoom)
            {
                return ended;
            }

            if (ended == PoolFill.Filled)
            {
                budget.Count(row.SourceSize);
                filled = true;
            }
            else if (ended != PoolFill.Held)
            {
                cut ??= ended;
            }
        }

        if (cut is { } stopped)
        {
            return stopped;
        }

        return filled ? PoolFill.Filled : PoolFill.Held;
    }

    /// <summary>Asks each source how often the files this server links to were played, keyed by entry key and item ID.</summary>
    private async Task<Dictionary<string, int>> PlaysAsync(IList<SyncItem> links, CancellationToken cancellationToken)
    {
        var plays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in links.Where(l => !string.IsNullOrEmpty(l.ServerKey)).GroupBy(l => l.ServerKey!, StringComparer.OrdinalIgnoreCase))
        {
            if (_config.Configuration.FindServer(group.Key) is not { IsEnabled: true, IsConfigured: true } server)
            {
                continue;
            }

            try
            {
                using var client = _clients.Create(server);
                foreach (var (itemId, count) in await client.GetPlaysAsync(group.Select(l => l.SourceItemId).ToList(), cancellationToken).ConfigureAwait(false))
                {
                    plays[server.Key + "|" + itemId] = count;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Could not read recent plays from '{Server}', so its titles count as unwatched this run", FormatUtilities.SanitizeForLog(server.DisplayName));
            }
        }

        return plays;
    }

    /// <summary>A title's score and reason this month.</summary>
    private static (double Score, PoolReason Reason) Rated(PlanTitle title, DateTime now)
        => (DepotPlanner.Score(title, now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)), PoolTitles.ReasonOf(title, now));
}
