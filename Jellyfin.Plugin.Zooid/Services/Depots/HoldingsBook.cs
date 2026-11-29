using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Files;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Keeps what each connection's pool cache holds, read again every Sync content run, so a play can find a holder of its file without asking.
/// Each holder is sent a vouch from each source this server pulls content from, and answers only titles from this server and those sources. A connection that could not be asked keeps what it last answered.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HoldingsBook
{
    private readonly IPluginConfigurationManager _config;
    private readonly ISourceServerClientFactory _clients;
    private readonly VouchCollector _vouches;
    private readonly ILogger<HoldingsBook> _logger;
    private readonly object _lock = new();
    private Dictionary<string, PoolHoldings> _byServer = new(StringComparer.Ordinal);
    private Dictionary<string, List<(string ServerId, string FileId)>> _byItem = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="HoldingsBook"/> class.
    /// </summary>
    /// <param name="config">Lists the connections.</param>
    /// <param name="clients">Builds a client for each connection.</param>
    /// <param name="vouches">Gathers the vouches each holdings request carries.</param>
    /// <param name="logger">Writes log entries.</param>
    public HoldingsBook(IPluginConfigurationManager config, ISourceServerClientFactory clients, VouchCollector vouches, ILogger<HoldingsBook> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(vouches);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _clients = clients;
        _vouches = vouches;
        _logger = logger;
    }

    /// <summary>
    /// Asks every connection that is on what its pool cache holds.
    /// </summary>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>A task that ends once every connection answered or failed.</returns>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var servers = _config.Configuration.Servers.Where(s => s is { IsEnabled: true, IsConfigured: true } && s.PeerId.Length > 0).ToList();
        var vouches = await _vouches.GatherAsync(cancellationToken).ConfigureAwait(false);

        // A holder needs no vouch from itself, so its own is left out of what it is sent.
        var answers = await Task.WhenAll(servers.Select(s => AskAsync(s, vouches.Where(v => !string.Equals(v.ServerId, s.PeerId, StringComparison.Ordinal)).ToList(), cancellationToken))).ConfigureAwait(false);
        lock (_lock)
        {
            var next = new Dictionary<string, PoolHoldings>(StringComparer.Ordinal);
            for (var i = 0; i < servers.Count; i++)
            {
                var (answered, holdings) = answers[i];
                if (!answered)
                {
                    if (_byServer.TryGetValue(servers[i].PeerId, out var kept))
                    {
                        next[servers[i].PeerId] = kept;
                    }
                }
                else if (holdings is not null)
                {
                    next[servers[i].PeerId] = holdings;
                }
            }

            Set(next);
        }
    }

    /// <summary>
    /// Gets what each connection's pool cache holds, by server ID.
    /// </summary>
    /// <returns>The holdings of each connection that answered with a pool.</returns>
    public IReadOnlyDictionary<string, PoolHoldings> All()
    {
        lock (_lock)
        {
            return new Dictionary<string, PoolHoldings>(_byServer, StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Finds the connections that hold a file in their pool cache, matched by its source and item and its size.
    /// </summary>
    /// <param name="sourceServerId">The ID of the source whose item the file is.</param>
    /// <param name="sourceItemId">The item's ID on that source.</param>
    /// <param name="size">The file's size, or 0 when unknown, which matches nothing.</param>
    /// <returns>Each holder that is still on, with the File ID it holds and how it rates this server.</returns>
    public IReadOnlyList<PoolHolder> Holders(string sourceServerId, string sourceItemId, long size)
    {
        if (string.IsNullOrEmpty(sourceServerId) || string.IsNullOrEmpty(sourceItemId) || size <= 0)
        {
            return Array.Empty<PoolHolder>();
        }

        List<(string ServerId, string FileId)> held;
        Dictionary<string, PoolHoldings> byServer;
        lock (_lock)
        {
            if (!_byItem.TryGetValue(Key(sourceServerId, sourceItemId), out var found))
            {
                return Array.Empty<PoolHolder>();
            }

            held = found.ToList();
            byServer = _byServer;
        }

        var servers = _config.Configuration.Servers;
        return held
            .Where(h => PieceList.SizeOf(h.FileId) == size)
            .Select(h => (Server: servers.FirstOrDefault(s => string.Equals(s.PeerId, h.ServerId, StringComparison.Ordinal)), h.FileId, h.ServerId))
            .Where(h => h.Server is { IsEnabled: true, IsConfigured: true })
            .Select(h => new PoolHolder(h.Server!, h.FileId, byServer[h.ServerId].ReaderRating))
            .ToList();
    }

    /// <summary>Replaces what is kept, and indexes every held file by its source and item. The caller holds the lock.</summary>
    private void Set(Dictionary<string, PoolHoldings> next)
    {
        var byItem = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (serverId, holdings) in next)
        {
            foreach (var file in (holdings.Titles ?? new List<HeldTitle>()).SelectMany(t => t.Files ?? new List<HeldFile>()))
            {
                if (string.IsNullOrEmpty(file.SourceServerId) || string.IsNullOrEmpty(file.SourceItemId) || PieceList.SizeOf(file.FileId) is null)
                {
                    continue;
                }

                var key = Key(file.SourceServerId, file.SourceItemId);
                if (!byItem.TryGetValue(key, out var list))
                {
                    byItem[key] = list = new List<(string, string)>();
                }

                list.Add((serverId, file.FileId));
            }
        }

        _byServer = next;
        _byItem = byItem;
    }

    /// <summary>Asks one connection for its titles from the sources that vouched for this server, and says whether it answered.</summary>
    private async Task<(bool Answered, PoolHoldings? Holdings)> AskAsync(SourceServer server, IReadOnlyList<HoldingsVouch> vouches, CancellationToken cancellationToken)
    {
        try
        {
            using var client = _clients.Create(server);
            return (true, await client.GetHoldingsAsync(vouches, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not read what '{Server}' holds in its pool cache, so what it last said is kept", FormatUtilities.SanitizeForLog(server.DisplayName));
            return (false, null);
        }
    }

    private static string Key(string sourceServerId, string sourceItemId) => sourceServerId + "|" + sourceItemId;
}
