using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Tasks.MetadataSync;
using Jellyfin.Plugin.Zooid.Tasks.PeopleSync;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.Information;

/// <summary>
/// Runs the full comparison for metadata and people, scan then apply for each, under one progress bar.
/// It is the scheduled safety net for anything the hints missed, including changes made while the plugin was down.
/// </summary>
public class SyncInformationTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly IServiceProvider _services;
    private readonly IPluginConfigurationManager _configManager;
    private readonly ILogger<SyncInformationTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SyncInformationTask"/> class.
    /// </summary>
    /// <param name="services">The service provider the sync type tasks are built from.</param>
    /// <param name="configManager">Reads and saves the plugin settings.</param>
    /// <param name="logger">Writes log entries.</param>
    public SyncInformationTask(IServiceProvider services, IPluginConfigurationManager configManager, ILogger<SyncInformationTask> logger)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(logger);

        _services = services;
        _configManager = configManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => ServerWording.Get(TranslationKeys.TaskSyncInformation);

    /// <inheritdoc />
    public string Key => "ZooidInformation";

    /// <inheritdoc />
    public string Description => ServerWording.Get(TranslationKeys.TaskSyncInformationDescription);

    /// <inheritdoc />
    public string Category => ServerWording.Get(TranslationKeys.TaskCategoryZooid);

    /// <inheritdoc />
    public bool IsHidden => !_configManager.Configuration.EnableMetadataSync && !_configManager.Configuration.EnablePeopleSync;

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public bool IsLogged => true;

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var config = _configManager.Configuration;
        var modules = new List<(Func<IScheduledTask> Refresh, Func<IScheduledTask> Sync)>();
        if (config.EnableMetadataSync)
        {
            modules.Add((
                () => ActivatorUtilities.CreateInstance<RefreshMetadataSyncTableTask>(_services),
                () => ActivatorUtilities.CreateInstance<SyncMissingMetadataTask>(_services)));
        }

        if (config.EnablePeopleSync)
        {
            modules.Add((
                () => ActivatorUtilities.CreateInstance<RefreshPeopleSyncTableTask>(_services),
                () => ActivatorUtilities.CreateInstance<SyncMissingPeopleTask>(_services)));
        }

        if (modules.Count == 0)
        {
            _logger.LogDebug("{Task}: no information module is enabled, nothing to do", Name);
            progress.Report(100);
            return;
        }

        var failures = new List<Exception>();
        var share = 100.0 / (modules.Count * 2);
        var offset = 0.0;
        foreach (var (refresh, sync) in modules)
        {
            var refreshed = await RunStepAsync(refresh, offset, share, progress, failures, cancellationToken).ConfigureAwait(false);
            offset += share;

            // A failed scan leaves the queue stale, so the apply is skipped.
            if (refreshed)
            {
                await RunStepAsync(sync, offset, share, progress, failures, cancellationToken).ConfigureAwait(false);
            }

            offset += share;
        }

        progress.Report(100);

        if (failures.Count > 0)
        {
            throw new AggregateException(ServerWording.Format(failures.Count == 1 ? TranslationKeys.TaskStepFailed : TranslationKeys.TaskStepsFailed, Name, failures.Count), failures);
        }
    }

    /// <summary>Runs one step and collects its failure, so the remaining steps still run and the task still shows failed.</summary>
    private async Task<bool> RunStepAsync(
        Func<IScheduledTask> create,
        double offset,
        double share,
        IProgress<double> progress,
        List<Exception> failures,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stepName = "a module step";
        try
        {
            var task = create();
            stepName = task.Name;
            _logger.LogDebug("{Task}: running {Step}", Name, stepName);
            await task.ExecuteAsync(new Progress<double>(p => progress.Report(offset + (share * Math.Clamp(p, 0, 100) / 100.0))), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "{Task}: {Step} failed, continuing with the remaining modules", Name, stepName);
            failures.Add(ex);
            progress.Report(offset + share);
            return false;
        }
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(6).Ticks
        }
    };
}
