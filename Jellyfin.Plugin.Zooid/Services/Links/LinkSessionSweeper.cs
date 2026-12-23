using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Once a minute, stops and later removes the link sessions on this server, the source, whose server
/// stopped reporting on them, so a viewer whose stop report was lost does not stay listed as playing.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class LinkSessionSweeper : StolonWorker
{
    /// <summary>How often stale link sessions are looked for.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly LinkPlaybackSessions _sessions;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkSessionSweeper"/> class.
    /// </summary>
    /// <param name="sessions">The link sessions to sweep.</param>
    /// <param name="logger">Writes log entries.</param>
    public LinkSessionSweeper(LinkPlaybackSessions sessions, ILogger<LinkSessionSweeper> logger)
        : base(logger)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        _sessions = sessions;
    }

    /// <inheritdoc />
    protected override TimeSpan? Interval => Every;

    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => _sessions.SweepAsync(DateTime.UtcNow);
}
