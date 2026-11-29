using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Asks each source a holdings caller names whether that caller is one of its connections, so a holder names a source's titles only to the source's own connections.
/// Each answer, yes or no, is kept for 10 minutes. A source that cannot be asked counts as no for that request and is asked again next time.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class SourceVouches
{
    /// <summary>How long a source's answer for one caller is kept.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);

    /// <summary>The most sources asked at once for one request.</summary>
    public const int MaxParallel = 8;

    /// <summary>How long one source may take to answer, so a source that is down cannot hold a holdings request for long.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private readonly IPluginConfigurationManager _config;
    private readonly ISourceServerClientFactory _clients;
    private readonly TimeProvider _time;
    private readonly ILogger<SourceVouches> _logger;
    private readonly ConcurrentDictionary<(string Source, string Caller), (bool Vouched, DateTimeOffset Until)> _answers = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceVouches"/> class.
    /// </summary>
    /// <param name="config">Lists this server's connections.</param>
    /// <param name="clients">Builds a client for each source.</param>
    /// <param name="time">The clock, which ends each kept answer.</param>
    /// <param name="logger">Writes log entries.</param>
    public SourceVouches(IPluginConfigurationManager config, ISourceServerClientFactory clients, TimeProvider time, ILogger<SourceVouches> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _clients = clients;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Picks the sources that vouch for a caller. A source counts only when it is an accepted connection that is on here, and it says the caller is one of its connections.
    /// </summary>
    /// <param name="callerId">The server ID of the server asking for holdings.</param>
    /// <param name="sources">The server IDs the caller names as its connections.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>The server IDs of the sources that vouch for the caller.</returns>
    public async Task<IReadOnlySet<string>> VouchedAsync(string callerId, IEnumerable<string> sources, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(callerId);
        ArgumentNullException.ThrowIfNull(sources);
        var now = _time.GetUtcNow();
        Prune(now);
        var servers = _config.Configuration.Servers;
        var vouched = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        var ask = new List<SourceServer>();
        foreach (var id in sources.Where(id => !string.IsNullOrEmpty(id) && !string.Equals(id, callerId, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            var source = servers.FirstOrDefault(s => s is { IsEnabled: true, IsConfigured: true } && string.Equals(s.PeerId, id, StringComparison.Ordinal));
            if (source is null)
            {
                continue;
            }

            if (_answers.TryGetValue((id, callerId), out var kept) && kept.Until > now)
            {
                if (kept.Vouched)
                {
                    vouched[id] = true;
                }

                continue;
            }

            ask.Add(source);
        }

        await ConcurrentTaskRunner.RunAsync(
            ask,
            async (source, token) =>
            {
                if (await AskAsync(source, callerId, token).ConfigureAwait(false) is not { } answer)
                {
                    return;
                }

                _answers[(source.PeerId, callerId)] = (answer, now + Keep);
                if (answer)
                {
                    vouched[source.PeerId] = true;
                }
            },
            MaxParallel,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return vouched.Keys.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Asks one source whether the caller is its connection, or gives null when it could not be asked.</summary>
    private async Task<bool?> AskAsync(SourceServer source, string callerId, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CallTimeout);
        try
        {
            using var client = _clients.Create(source);
            return await client.VouchAsync(callerId, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not ask '{Server}' whether a holdings caller is its connection, so its titles are left out of this answer", FormatUtilities.SanitizeForLog(source.DisplayName));
            return null;
        }
    }

    /// <summary>Forgets every answer that ran out, so answers for servers long gone do not pile up.</summary>
    private void Prune(DateTimeOffset now)
    {
        foreach (var (key, answer) in _answers)
        {
            if (answer.Until <= now)
            {
                _answers.TryRemove(key, out _);
            }
        }
    }
}
