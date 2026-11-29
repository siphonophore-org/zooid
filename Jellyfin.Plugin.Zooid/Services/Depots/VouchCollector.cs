using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Gathers from each source this server pulls content from a vouch that this server is its connection, which holdings requests carry.
/// Each vouch is kept until shortly before it runs out. A source that cannot be reached gives no vouch, and one no longer pulled from is forgotten.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class VouchCollector
{
    /// <summary>How long before a vouch runs out it is asked for again.</summary>
    public static readonly TimeSpan RefreshBefore = TimeSpan.FromMinutes(10);

    /// <summary>The most sources asked at once.</summary>
    public const int MaxParallel = 8;

    /// <summary>How long one source may take to answer, so a source that is down cannot hold up the holdings for long.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private readonly IPluginConfigurationManager _config;
    private readonly ISourceServerClientFactory _clients;
    private readonly IdentityStore _identity;
    private readonly TimeProvider _time;
    private readonly ILogger<VouchCollector> _logger;
    private readonly ConcurrentDictionary<string, (string Vouch, DateTimeOffset RefreshAt)> _kept = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="VouchCollector"/> class.
    /// </summary>
    /// <param name="config">Lists this server's sources.</param>
    /// <param name="clients">Builds a client for each source.</param>
    /// <param name="identity">Gives this server's ID, which each vouch must name.</param>
    /// <param name="time">The clock, which says when a vouch is asked for again.</param>
    /// <param name="logger">Writes log entries.</param>
    public VouchCollector(IPluginConfigurationManager config, ISourceServerClientFactory clients, IdentityStore identity, TimeProvider time, ILogger<VouchCollector> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _clients = clients;
        _identity = identity;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Gives a vouch from each source this server pulls content from, asking again each source whose vouch is missing or about to run out.
    /// </summary>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>One vouch for each source that gave one, checked against that source's key.</returns>
    public async Task<IReadOnlyList<HoldingsVouch>> GatherAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var sources = _config.Configuration.Servers
            .Where(s => s.Pulls && s.Takes(HintKind.Content) && s.PeerId.Length > 0)
            .DistinctBy(s => s.PeerId, StringComparer.Ordinal)
            .ToList();
        var ids = sources.Select(s => s.PeerId).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _kept.Keys.Where(id => !ids.Contains(id)))
        {
            _kept.TryRemove(id, out _);
        }

        var ask = sources.Where(s => !_kept.TryGetValue(s.PeerId, out var kept) || kept.RefreshAt <= now).ToList();
        var selfId = ask.Count == 0 ? string.Empty : _identity.ServerId();
        await ConcurrentTaskRunner.RunAsync(
            ask,
            async (source, token) =>
            {
                var vouch = await AskAsync(source, selfId, now, token).ConfigureAwait(false);
                if (vouch is null)
                {
                    _kept.TryRemove(source.PeerId, out _);
                    return;
                }

                _kept[source.PeerId] = (vouch, ConnectionVouch.ExpiresOf(vouch)!.Value - RefreshBefore);
            },
            MaxParallel,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return sources
            .Where(s => _kept.ContainsKey(s.PeerId))
            .Select(s => new HoldingsVouch { ServerId = s.PeerId, Vouch = _kept[s.PeerId].Vouch })
            .ToList();
    }

    /// <summary>Asks one source for its vouch, and gives null when it could not be asked or its vouch does not hold.</summary>
    private async Task<string?> AskAsync(SourceServer source, string selfId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CallTimeout);
        try
        {
            using var client = _clients.Create(source);
            var vouch = await client.GetVouchAsync(deadline.Token).ConfigureAwait(false);
            if (ConnectionVouch.Check(vouch, source.PeerId, source.Identity?.SigningPublicKey, selfId, now))
            {
                return vouch;
            }

            _logger.LogDebug("'{Server}' gave a vouch that does not hold, so holders leave out its titles", FormatUtilities.SanitizeForLog(source.DisplayName));
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not get a vouch from '{Server}', so holders leave out its titles", FormatUtilities.SanitizeForLog(source.DisplayName));
            return null;
        }
    }
}
