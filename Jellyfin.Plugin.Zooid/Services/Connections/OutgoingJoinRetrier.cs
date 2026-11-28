using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Every few minutes, tries again the joins this server started that wait on the other server's admin,
/// so a join finishes on its own once that admin accepts it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class OutgoingJoinRetrier : BackgroundService
{
    /// <summary>How often waiting joins are tried again.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly JoinService _joins;
    private readonly ILogger<OutgoingJoinRetrier> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutgoingJoinRetrier"/> class.
    /// </summary>
    /// <param name="joins">Tries the joins.</param>
    /// <param name="logger">Writes failures.</param>
    public OutgoingJoinRetrier(JoinService joins, ILogger<OutgoingJoinRetrier> logger)
    {
        ArgumentNullException.ThrowIfNull(joins);
        ArgumentNullException.ThrowIfNull(logger);
        _joins = joins;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                // One failed round must not end the service.
                try
                {
                    await _joins.RetryOutgoingAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not try the waiting joins again");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
