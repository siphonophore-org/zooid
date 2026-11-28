using System;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Registers a scheduled task's write with the apply guard, and afterwards records the stamp the copied value carries.
/// The stamp is the peer's own, so a copy never looks newer than the edit it came from.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class AppliedVersionRecorder
{
    private readonly ApplyGuard _guard;
    private readonly VersionConflictResolver _resolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppliedVersionRecorder"/> class.
    /// </summary>
    /// <param name="guard">Marks a write so its save raises no hint.</param>
    /// <param name="resolver">Reads the peer's stamps and records them here.</param>
    public AppliedVersionRecorder(ApplyGuard guard, VersionConflictResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(resolver);

        _guard = guard;
        _resolver = resolver;
    }

    /// <summary>Registers a write with the guard.</summary>
    /// <param name="kind">The sync type of the object being written.</param>
    /// <param name="localKey">This server's key for the object.</param>
    /// <returns>A handle to dispose when the write is done, or null when there is no key.</returns>
    public IDisposable? Enter(HintKind kind, string localKey)
        => string.IsNullOrEmpty(localKey) ? null : _guard.Enter(HintProtocol.GuardKey(kind, localKey));

    /// <summary>Registers a write that may touch any object of a kind as a side effect.</summary>
    /// <param name="kind">The sync type whose objects the write may touch.</param>
    /// <returns>A handle to dispose when the write is done.</returns>
    public IDisposable EnterAll(HintKind kind) => _guard.Enter(HintProtocol.GuardAllKey(kind));

    /// <summary>
    /// Records the stamp that belongs to a value copied from a peer, using the one the scan read with the value.
    /// </summary>
    /// <param name="kind">The sync type of the copied value.</param>
    /// <param name="localKey">This server's key for the object.</param>
    /// <param name="source">The peer the value came from.</param>
    public void Record(HintKind kind, string localKey, ScanSource? source)
    {
        if (string.IsNullOrEmpty(localKey) || source is null)
        {
            return;
        }

        _resolver.PromotePending(kind, localKey);
    }
}
