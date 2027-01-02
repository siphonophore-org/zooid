using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>
/// Collects converted files. A row whose source is still converting its file stays queued, and this asks again until the file is ready and then downloads it.
/// The rows themselves say what is waited for, so a restart loses nothing.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ConversionWaiter : StolonWorker
{
    /// <summary>How many of a server's files are asked about at once. The source converts one at a time, so more would only add requests.</summary>
    public const int AskedPerServer = 5;

    private readonly IServiceProvider _services;
    private readonly IPluginConfigurationManager _configManager;
    private readonly ISourceServerClientFactory _clients;
    private readonly ConversionAsks _asks;
    private readonly ILogger<ConversionWaiter> _logger;

    /// <summary>Initializes a new instance of the <see cref="ConversionWaiter"/> class.</summary>
    /// <param name="services">Builds the download step and gives the sync table.</param>
    /// <param name="configManager">Reads the plugin settings.</param>
    /// <param name="clients">Builds the client for each source.</param>
    /// <param name="asks">Remembers which server converts each file.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="time">The clock.</param>
    public ConversionWaiter(IServiceProvider services, IPluginConfigurationManager configManager, ISourceServerClientFactory clients, ConversionAsks asks, ILogger<ConversionWaiter> logger, TimeProvider time)
        : base(logger, time)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(asks);
        ArgumentNullException.ThrowIfNull(logger);
        _services = services;
        _configManager = configManager;
        _clients = clients;
        _asks = asks;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override TimeSpan? Interval => TimeSpan.FromSeconds(20);

    /// <summary>Says whether a row waits for its source to convert its file.</summary>
    /// <param name="row">The row.</param>
    /// <returns><c>true</c> when it does.</returns>
    public static bool Waits(SyncItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Status == SyncStatus.Queued && ReasonText.Is(row.Reason, TranslationKeys.RowConverting);
    }

    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => CollectAsync(cancellationToken);

    /// <summary>Asks every server about the files this one waits for, and downloads the ones that are ready.</summary>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>How many files arrived.</returns>
    public async Task<int> CollectAsync(CancellationToken cancellationToken)
    {
        var config = _configManager.Configuration;
        if (!config.EnableContentSync)
        {
            return 0;
        }

        var waiting = _services.GetRequiredService<ContentSyncTableManager>().GetByStatus(SyncStatus.Queued).Where(Waits).ToLookup(row => row.ServerKey, StringComparer.OrdinalIgnoreCase);
        var arrived = 0;
        foreach (var server in waiting.Count == 0 ? [] : config.GetPullServers())
        {
            var mapped = server.GetEnabledLibraryMappings().Select(m => m.SourceLibraryId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = waiting[server.Key].Where(row => mapped.Contains(row.SourceLibraryId)).OrderBy(row => row.Id).Take(AskedPerServer).ToList();
            if (rows.Count > 0)
            {
                arrived += await CollectFromAsync(server, rows, cancellationToken).ConfigureAwait(false);
            }
        }

        return arrived;
    }

    private async Task<int> CollectFromAsync(SourceServer server, System.Collections.Generic.List<SyncItem> rows, CancellationToken cancellationToken)
    {
        var arrived = 0;
        try
        {
            using var client = _clients.Create(server);
            var wish = ConversionProfiles.WishOf(_configManager.Configuration);
            foreach (var row in rows)
            {
                // Asked first, so a server that is away costs no row its turn.
                var converts = wish is not null && await client.ConvertsAsync(cancellationToken).ConfigureAwait(false);

                // The download step asks any other server that converts the file, and picks one again when a restart forgot which.
                if (converts && Guid.TryParse(row.SourceItemId, out var itemId) && string.Equals(_asks.ServerFor(row.SourceItemId), server.Key, StringComparison.OrdinalIgnoreCase)
                    && (await client.AskConvertedAsync(itemId, wish!, cancellationToken).ConfigureAwait(false)).State is ConversionState.Queued or ConversionState.Working)
                {
                    continue;
                }

                var step = ActivatorUtilities.CreateInstance<SyncMissingContentTask>(_services);
                arrived += await step.ApplyRowAsync(row, new ScanSource(server, client, 0), cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
        }
        catch (ModuleBusyException)
        {
            _logger.LogDebug("A Content run is active, so converted files are collected after it");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException or System.Text.Json.JsonException or InvalidOperationException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogDebug(ex, "Could not ask '{Server}' about converted files", FormatUtilities.SanitizeForLog(server.DisplayName));
        }

        return arrived;
    }
}
