using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Model.Tasks;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>
/// The pool cache's step of Sync content: reads what every connection holds, so a play can find a holder without asking.
/// Every server runs it, holder or not.
/// </summary>
public class ReadHoldingsTask : PluginScheduledTask
{
    private readonly DepotRunner _runner;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReadHoldingsTask"/> class.
    /// </summary>
    /// <param name="runner">Reads the holdings.</param>
    public ReadHoldingsTask(DepotRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
    }

    /// <inheritdoc />
    public override string Name => ServerWording.Get(TranslationKeys.TaskReadHoldings);

    /// <inheritdoc />
    public override string Key => "ZooidHoldings";

    /// <inheritdoc />
    public override string Description => ServerWording.Get(TranslationKeys.TaskReadHoldingsDescription);

    /// <inheritdoc />
    public override string Category => ServerWording.Get(TranslationKeys.LabelContentSync);

    /// <summary>
    /// Runs as a step of Sync content, so it leaves the task list like the other sync type steps.
    /// </summary>
    /// <inheritdoc />
    public override bool IsHidden => true;

    /// <inheritdoc />
    public override async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        await _runner.RefreshHoldingsAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }
}
