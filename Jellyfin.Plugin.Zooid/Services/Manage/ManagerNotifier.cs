using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Manage;

/// <summary>
/// Tells the connection named under Manager that it manages this server, and tells the one it replaced that it does not.
/// It tells at start, at once when Manager changes, every two minutes while the manager cannot be reached, and every six hours after.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ManagerNotifier : BackgroundService
{
    /// <summary>How long to wait before telling a manager that could not be reached again.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(2);

    /// <summary>How long to wait before telling a manager that heard again.</summary>
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromHours(6);

    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    private readonly IPluginConfigurationManager _config;
    private readonly ISourceServerClientFactory _clients;
    private readonly ILogger<ManagerNotifier> _logger;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly object _gate = new();
    private string _told = string.Empty;
    private string _untold = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="ManagerNotifier"/> class.
    /// </summary>
    /// <param name="config">Reads Manager.</param>
    /// <param name="clients">Builds a client for each manager told.</param>
    /// <param name="logger">Writes log entries.</param>
    public ManagerNotifier(IPluginConfigurationManager config, ISourceServerClientFactory clients, ILogger<ManagerNotifier> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _clients = clients;
        _logger = logger;
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// Tells the manager it manages this server, and the one it replaced, if any, that it does not.
    /// A replaced manager that cannot be reached is told on the next try.
    /// </summary>
    /// <param name="cancellationToken">Cancels the notices.</param>
    /// <returns>Whether the manager heard, or true with no manager.</returns>
    public async Task<bool> NotifyAsync(CancellationToken cancellationToken)
    {
        var now = _config.Configuration.ManagerServerId ?? string.Empty;
        string replaced;
        lock (_gate)
        {
            if (!string.Equals(_told, now, StringComparison.Ordinal) && _told.Length > 0)
            {
                _untold = _told;
            }

            _told = now;
            replaced = _untold;
        }

        if (replaced.Length > 0 && !string.Equals(replaced, now, StringComparison.Ordinal) && await TellAsync(replaced, false, cancellationToken).ConfigureAwait(false))
        {
            lock (_gate)
            {
                if (string.Equals(_untold, replaced, StringComparison.Ordinal))
                {
                    _untold = string.Empty;
                }
            }
        }

        return now.Length == 0 || await TellAsync(now, true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var heard = await NotifyAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                await _wake.WaitAsync(heard && _untold.Length == 0 ? RepeatEvery : RetryEvery, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        lock (_gate)
        {
            if (string.Equals(_told, _config.Configuration.ManagerServerId ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }
        }

        // A save never waits on a notice, so the loop is woken to send it.
        if (_wake.CurrentCount == 0)
        {
            try
            {
                _wake.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    private async Task<bool> TellAsync(string serverId, bool manages, CancellationToken cancellationToken)
    {
        if (_config.Configuration.Servers.Find(s => string.Equals(s.PeerId, serverId, StringComparison.Ordinal)) is not { IsEnabled: true, IsConfigured: true } server)
        {
            return true;
        }

        // A notice that fails is sent again by the loop, so it must never throw.
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(SendTimeout);
            using var client = _clients.Create(server);
            await client.SendManageNoticeAsync(manages, deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Could not tell '{Server}' whether it manages this server, so it is told again in {Minutes} minutes", FormatUtilities.SanitizeForLog(server.DisplayName), RetryEvery.TotalMinutes);
            return false;
        }
    }
}
