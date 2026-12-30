using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.History;

/// <summary>
/// Carries history changes as they happen. It syncs the matches a change touches, and tells each connection that syncs an offered user to read again.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HistoryWorker : StolonWorker
{
    /// <summary>How long changes gather before they are synced, since one press of play saves several times.</summary>
    public static readonly TimeSpan Gather = TimeSpan.FromSeconds(3);

    /// <summary>How long to wait before trying a connection that failed again.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    private readonly IUserDataManager _userData;
    private readonly IPluginConfigurationManager _config;
    private readonly ApplyGuard _guard;
    private readonly HistoryStore _store;
    private readonly HistorySync _sync;
    private readonly ISourceServerClientFactory _clients;
    private readonly ILogger<HistoryWorker> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<(Guid UserId, Guid ItemId), DateTime> _changes = new();
    private readonly HashSet<string> _read = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tell = new(StringComparer.Ordinal);
    private string _settings = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryWorker"/> class.
    /// </summary>
    /// <param name="userData">Raises an event when a user's state changes.</param>
    /// <param name="config">Says which users are offered and matched.</param>
    /// <param name="guard">Tells a write that came from a connection from one made here.</param>
    /// <param name="store">Records the changes.</param>
    /// <param name="sync">Syncs the matches.</param>
    /// <param name="clients">Builds a client for each connection told.</param>
    /// <param name="logger">Writes log entries.</param>
    public HistoryWorker(IUserDataManager userData, IPluginConfigurationManager config, ApplyGuard guard, HistoryStore store, HistorySync sync, ISourceServerClientFactory clients, ILogger<HistoryWorker> logger)
        : base(logger)
    {
        ArgumentNullException.ThrowIfNull(userData);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(logger);
        _userData = userData;
        _config = config;
        _guard = guard;
        _store = store;
        _sync = sync;
        _clients = clients;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override TimeSpan? Interval
    {
        get
        {
            lock (_gate)
            {
                return _read.Count > 0 ? RetryEvery : null;
            }
        }
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _userData.UserDataSaved += OnUserDataSaved;
        _store.Recorded += OnRecorded;
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        SettingsChanged();
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _userData.UserDataSaved -= OnUserDataSaved;
        _store.Recorded -= OnRecorded;
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// Syncs a connection's matches soon, since it said something changed there. A connection whose Direction is not Sync is not heard.
    /// </summary>
    /// <param name="serverKey">The connection's entry key.</param>
    public void ReadSoon(string serverKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverKey);
        if (!_config.Configuration.EnableHistorySync || _config.Configuration.Servers.Find(s => s.Key == serverKey) is not { Syncs: true, HistoryMatches.Count: > 0 })
        {
            return;
        }

        lock (_gate)
        {
            _read.Add(serverKey);
        }

        Wake();
    }

    /// <summary>
    /// Syncs every match when the matched users or a Direction changed since the last look.
    /// </summary>
    public void SettingsChanged()
    {
        var config = _config.Configuration;
        var servers = config.EnableHistorySync ? config.Servers.Where(s => s.Syncs && s.HistoryMatches.Count > 0).ToList() : new List<SourceServer>();
        var settings = config.HistorySyncFavorites + string.Concat(servers.SelectMany(s => s.HistoryMatches.Select(m => "|" + s.Key + m.SourceUserId + m.LocalUserId)));
        lock (_gate)
        {
            if (settings == _settings || servers.Count == 0)
            {
                _settings = settings;
                return;
            }

            _settings = settings;
            _read.UnionWith(servers.Select(s => s.Key));
        }

        Wake();
    }

    /// <summary>
    /// Records the gathered changes, then syncs the matches they touch and tells the connections that sync an offered user, on the connections whose Direction is Sync.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>A task that completes when the work is done.</returns>
    public async Task CarryAsync(CancellationToken cancellationToken)
    {
        List<KeyValuePair<(Guid UserId, Guid ItemId), DateTime>> changes;
        lock (_gate)
        {
            changes = _changes.ToList();
            _changes.Clear();
        }

        foreach (var ((userId, itemId), at) in changes)
        {
            _store.Record(userId, itemId, at, null);
        }

        List<string> read;
        lock (_gate)
        {
            read = _read.ToList();
            _read.Clear();
        }

        foreach (var key in read)
        {
            if (await _sync.RunAsync(false, new[] { key }, null, cancellationToken).ConfigureAwait(false) > 0)
            {
                lock (_gate)
                {
                    _read.Add(key);
                }
            }
        }

        // Told last, so a change this sync brought in is passed on in the same run.
        List<string> tell;
        lock (_gate)
        {
            tell = _tell.ToList();
            _tell.Clear();
        }

        foreach (var server in _config.Configuration.Servers.Where(s => s.Syncs && tell.Contains(s.Key)).ToList())
        {
            await TellAsync(server, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Gather, cancellationToken).ConfigureAwait(false);
        await CarryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool Holds(IEnumerable<string> ids, Guid userId) => ids.Any(id => Guid.TryParse(id, out var guid) && guid == userId);

    private async Task TellAsync(SourceServer server, CancellationToken cancellationToken)
    {
        // The connection reads everything on its own schedule too, so a notice that is lost only costs time.
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(SendTimeout);
            using var client = _clients.Create(server);
            await client.SendHistoryChangedAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not tell '{Server}' that history changed", FormatUtilities.SanitizeForLog(server.DisplayName));
        }
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        // Jellyfin saves the position every few seconds during a play, and the stop carries the last one.
        if (e?.Item is not { IsFolder: false } item || e.SaveReason is UserDataSaveReason.PlaybackProgress or UserDataSaveReason.PlaybackStart)
        {
            return;
        }

        var config = _config.Configuration;
        if (!config.EnableHistorySync || _guard.IsApplying(UserHistory.GuardKey(e.UserId, item.Id))
            || !config.Servers.Exists(s => Holds(s.HistoryUserIds, e.UserId) || Holds(s.HistoryMatches.Select(m => m.LocalUserId), e.UserId)))
        {
            return;
        }

        lock (_gate)
        {
            _changes[(e.UserId, item.Id)] = DateTime.UtcNow;
        }

        Wake();
    }

    private void OnRecorded(object? sender, HistoryRecordedEventArgs e)
    {
        var servers = _config.Configuration.Servers.Where(s => s.Syncs && s.Key != e.Origin).ToList();
        lock (_gate)
        {
            _read.UnionWith(servers.Where(s => Holds(s.HistoryMatches.Select(m => m.LocalUserId), e.UserId)).Select(s => s.Key));
            _tell.UnionWith(servers.Where(s => Holds(s.HistoryUserIds, e.UserId)).Select(s => s.Key));
        }

        if (e.Origin is not null)
        {
            Wake();
        }
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => SettingsChanged();
}
