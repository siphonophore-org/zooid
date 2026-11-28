using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// The pool cache's share of the link cache's budget. Both caches sit in the one cache location under one Cache size,
/// and this cache's lock decides every byte for both, so neither can take room the other was given.
/// </summary>
public sealed partial class LinkCache
{
    private PoolStore? _pool;
    private string? _poolMarker;
    private long _poolReserved;

    /// <summary>
    /// The pool cache beside this cache's folder, or null while this server has no pool share.
    /// </summary>
    /// <returns>The pool's store, which reads offline until it is set up and while its drive is missing.</returns>
    public PoolStore? Pool()
    {
        var config = _configManager.Configuration;
        if (!config.IsHolder || Path.GetDirectoryName(Root) is not { Length: > 0 } location)
        {
            return null;
        }

        lock (_lock)
        {
            var root = Path.Combine(location, PoolStore.FolderName);
            if (_pool is null || !string.Equals(_pool.Root, root, StringComparison.Ordinal) || !string.Equals(_poolMarker, config.PoolMarker, StringComparison.Ordinal))
            {
                _pool = new PoolStore(location, config.PoolMarker, _logger);
                _poolMarker = config.PoolMarker;
            }

            return _pool;
        }
    }

    /// <summary>The most the pool cache may hold: Pool share of Cache size.</summary>
    /// <returns>The bytes, or 0 while there is no pool share.</returns>
    public long PoolLimitBytes()
    {
        var percent = _configManager.Configuration.PoolSharePercent;
        return Pool() is null ? 0 : (long)(LimitBytes() * (percent / 100.0));
    }

    /// <summary>The order pool files go in when room is needed: the lowest plan score first, then the one read longest ago.</summary>
    /// <param name="entries">The pool's files.</param>
    /// <returns>The files, first to go first.</returns>
    public static IEnumerable<PoolEntry> PoolRemovalOrder(IEnumerable<PoolEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.OrderBy(e => e.Score).ThenBy(e => e.LastReadUtc ?? e.FilledUtc).ThenBy(e => e.FileId, StringComparer.Ordinal);
    }

    /// <summary>
    /// Makes room for one pool fill and holds it until the handle is disposed. The pool's own files go in its removal
    /// order until the pool, with <paramref name="incoming"/> more bytes, fits Pool share and both caches fit Cache size.
    /// Cached links are never dropped for the pool.
    /// </summary>
    /// <param name="incoming">The size of the file about to be filled.</param>
    /// <param name="keepTitles">Titles whose files must not go, such as the one being filled.</param>
    /// <param name="alreadyHere">The bytes of the file a kept part file already holds, which count once, inside <paramref name="incoming"/>.</param>
    /// <returns>The held room, or null when the pool is offline or the file does not fit.</returns>
    public IDisposable? ReservePoolRoom(long incoming, IReadOnlySet<string> keepTitles, long alreadyHere = 0)
    {
        ArgumentNullException.ThrowIfNull(keepTitles);
        lock (_lock)
        {
            var pool = Pool();
            if (pool is null || !pool.IsOnline() || incoming <= 0)
            {
                return null;
            }

            var limit = LimitBytes();
            var share = (long)(limit * (_configManager.Configuration.PoolSharePercent / 100.0));
            var room = Math.Min(share, limit - UsedBytes() - DownloadingBytes());
            var held = PoolHeldBytes() - Math.Clamp(alreadyHere, 0, incoming);
            foreach (var next in PoolRemovalOrder(pool.List()).Where(e => !keepTitles.Contains(e.TitleId) && !PoolPlaying(e)).ToList())
            {
                if (held + incoming <= room)
                {
                    break;
                }

                if (pool.Remove(next.FileId))
                {
                    _logger.LogDebug("Dropped {File} from the pool cache to make room", next.FileId);
                    held -= next.Size;
                }
            }

            if (held + incoming > room)
            {
                return null;
            }

            _poolReserved += incoming;
            return new PoolRoom(this, incoming);
        }
    }

    /// <summary>
    /// What the pool holds on the disk: its whole files, and the larger of its part files and the room held for fills.
    /// </summary>
    private long PoolHeldBytes()
    {
        if (Pool() is not { } pool || !pool.IsOnline())
        {
            return 0;
        }

        return pool.UsedBytes() + Math.Max(pool.PartBytes(), Interlocked.Read(ref _poolReserved));
    }

    /// <summary>
    /// Drops pool files in the pool's removal order until what the pool holds is at most <paramref name="allowed"/>.
    /// The caller holds the lock.
    /// </summary>
    /// <returns>What the pool holds afterwards.</returns>
    private long DropPoolFor(long allowed)
    {
        var held = PoolHeldBytes();
        if (held <= allowed || Pool() is not { } pool)
        {
            return held;
        }

        foreach (var next in PoolRemovalOrder(pool.List()).Where(e => !PoolPlaying(e)).ToList())
        {
            if (held <= allowed)
            {
                break;
            }

            if (pool.Remove(next.FileId))
            {
                _logger.LogDebug("Dropped {File} from the pool cache to make room", next.FileId);
                held -= next.Size;
            }
        }

        return held;
    }

    /// <summary>Whether a pool file was read lately enough that a viewer may be playing it, which keeps it from being dropped.</summary>
    private bool PoolPlaying(PoolEntry entry) => entry.LastReadUtc is { } read && _now() - read < DepotRunner.PlayingWindow;

    /// <summary>Lets go of room held for a pool fill.</summary>
    private void ReleasePoolRoom(long bytes)
    {
        lock (_lock)
        {
            _poolReserved = Math.Max(0, _poolReserved - bytes);
        }
    }

    /// <summary>Room held for one pool fill, given back once.</summary>
    private sealed class PoolRoom : IDisposable
    {
        private LinkCache? _owner;
        private readonly long _bytes;

        public PoolRoom(LinkCache owner, long bytes)
        {
            _owner = owner;
            _bytes = bytes;
        }

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleasePoolRoom(_bytes);
    }
}
