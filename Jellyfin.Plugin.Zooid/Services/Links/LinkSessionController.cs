using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Keeps a link session on the source alive while the linking server reports on it. It takes no commands, since
/// only the linking server controls its own viewers, so the source's dashboard shows no controls for it.
/// </summary>
public sealed class LinkSessionController : ISessionController
{
    /// <summary>How long after the last report the session still counts as active.</summary>
    public static readonly TimeSpan ActiveFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long after the last report the session is removed. It is longer than the 16 minutes the
    /// dashboard lists a device for, so the dashboard sees the session idle before it is gone.
    /// </summary>
    public static readonly TimeSpan RemoveAfter = TimeSpan.FromMinutes(20);

    private long _lastReportTicks = DateTime.UtcNow.Ticks;

    /// <inheritdoc />
    public bool IsSessionActive => ActiveAt(DateTime.UtcNow);

    /// <inheritdoc />
    public bool SupportsMediaControl => false;

    /// <summary>Whether the session still counts as active at <paramref name="now"/>.</summary>
    /// <param name="now">The time to check.</param>
    /// <returns><c>true</c> when the session is active.</returns>
    public bool ActiveAt(DateTime now) => now - new DateTime(Interlocked.Read(ref _lastReportTicks), DateTimeKind.Utc) < ActiveFor;

    /// <summary>Whether the session has gone unreported long enough to be removed at <paramref name="now"/>.</summary>
    /// <param name="now">The time to check.</param>
    /// <returns><c>true</c> when the session may be removed.</returns>
    public bool RemovableAt(DateTime now) => now - new DateTime(Interlocked.Read(ref _lastReportTicks), DateTimeKind.Utc) >= RemoveAfter;

    /// <summary>Records that the linking server reported on this session.</summary>
    public void Touch() => Touch(DateTime.UtcNow);

    /// <summary>Records that the linking server reported on this session at <paramref name="at"/>.</summary>
    /// <param name="at">When the report arrived.</param>
    public void Touch(DateTime at) => Interlocked.Exchange(ref _lastReportTicks, at.Ticks);

    /// <inheritdoc />
    public Task SendMessage<T>(SessionMessageType name, Guid messageId, T data, CancellationToken cancellationToken) => Task.CompletedTask;
}
