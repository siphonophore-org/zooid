using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Depots;
using MediaBrowser.Model.Tasks;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>
/// Reads every connection's holdings, then plans, drops, and fills this server's pool, up to Files per run and Size per run.
/// It is its own scheduled task, listed while this server is a holder.
/// </summary>
public class FillPoolTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly IPluginConfigurationManager _config;
    private readonly DepotRunner _runner;

    /// <summary>
    /// Initializes a new instance of the <see cref="FillPoolTask"/> class.
    /// </summary>
    /// <param name="config">Says whether content sync is on and this server is a holder.</param>
    /// <param name="runner">Runs the pool cache.</param>
    public FillPoolTask(IPluginConfigurationManager config, DepotRunner runner)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(runner);
        _config = config;
        _runner = runner;
    }

    /// <inheritdoc />
    public string Name => ServerWording.Get(TranslationKeys.TaskFillPoolCache);

    /// <inheritdoc />
    public string Key => "ZooidPool";

    /// <inheritdoc />
    public string Description => ServerWording.Get(TranslationKeys.TaskFillPoolCacheDescription);

    /// <inheritdoc />
    public string Category => ServerWording.Get(TranslationKeys.TaskCategoryZooid);

    /// <inheritdoc />
    public bool IsHidden => !(_config.Configuration.EnableContentSync && _config.Configuration.IsHolder);

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public bool IsLogged => true;

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(6).Ticks
        }
    };

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return _config.Configuration.EnableContentSync && _config.Configuration.IsHolder ? _runner.RunAsync(progress, cancellationToken) : Task.CompletedTask;
    }
}
