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
/// The pool cache's step of Sync content: reads every connection's holdings, then plans, drops, and fills this server's pool.
/// It runs after Copy content, so a pool fill never holds up a copy.
/// </summary>
public class FillPoolTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly IPluginConfigurationManager _config;
    private readonly DepotRunner _runner;

    /// <summary>
    /// Initializes a new instance of the <see cref="FillPoolTask"/> class.
    /// </summary>
    /// <param name="config">Says whether content sync is on.</param>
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
    public string Category => ServerWording.Get(TranslationKeys.LabelContentSync);

    /// <summary>
    /// Runs as a step of Sync content, so it leaves the task list like the other sync type steps.
    /// </summary>
    /// <inheritdoc />
    public bool IsHidden => true;

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public bool IsLogged => true;

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return _config.Configuration.EnableContentSync ? _runner.RunAsync(progress, cancellationToken) : Task.CompletedTask;
    }
}
