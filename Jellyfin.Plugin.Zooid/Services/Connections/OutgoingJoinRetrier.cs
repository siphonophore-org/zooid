using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Every few minutes, tries again the joins this server started that wait on the other server's admin,
/// so a join finishes on its own once that admin accepts it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class OutgoingJoinRetrier : StolonWorker
{
    /// <summary>How often waiting joins are tried again.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly JoinService _joins;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutgoingJoinRetrier"/> class.
    /// </summary>
    /// <param name="joins">Tries the joins.</param>
    /// <param name="logger">Writes failures.</param>
    public OutgoingJoinRetrier(JoinService joins, ILogger<OutgoingJoinRetrier> logger)
        : base(logger)
    {
        ArgumentNullException.ThrowIfNull(joins);
        _joins = joins;
    }

    /// <inheritdoc />
    protected override TimeSpan? Interval => Every;

    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => _joins.RetryOutgoingAsync(cancellationToken);
}
