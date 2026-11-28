using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// The link streams this server is serving, for its limits. A player reads a file in many requests,
/// with gaps while it buffers or seeks, so a stream counts while a request is open and for a short
/// while after the last one ends.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class LinkSessions
{
    /// <summary>How long a stream still counts after its last request ended.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(90);

    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private readonly Dictionary<(string Peer, string Viewer, Guid Item), Stream> _streams = new();
    private readonly Dictionary<string, int> _fills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpeedBucket> _speeds = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Peer, Guid Item), (DateTime Since, long Spent)> _probes = new();

    /// <summary>
    /// The most of one file a server may read in an hour to probe it, with no viewer and no stream
    /// counted. A probe reads the start and end of a file, so this is twice what a calling server
    /// spends on one, and far less than a film.
    /// </summary>
    public const long ProbeAllowance = 2 * LinkGrants.ProbeBudget;

    private static readonly TimeSpan ProbeWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// The most cache downloads one server may hold open at once. A linking server downloads one file
    /// at a time, so this only stops a server from using the download flag to stream uncounted.
    /// </summary>
    public const int MaxFillsPerPeer = 2;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkSessions"/> class.
    /// </summary>
    public LinkSessions()
        : this(() => DateTime.UtcNow)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkSessions"/> class.
    /// </summary>
    /// <param name="now">Reads the current time, so a test can move it.</param>
    public LinkSessions(Func<DateTime> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        _now = now;
    }

    /// <summary>Marks a request for a stream as open until the returned handle is disposed.</summary>
    /// <param name="peerKey">The linking server's key.</param>
    /// <param name="viewerId">The opaque ID of the viewer streaming.</param>
    /// <param name="itemId">The item streamed.</param>
    /// <returns>Ends the request when disposed.</returns>
    public IDisposable Open(string peerKey, string viewerId, Guid itemId) => Open(peerKey, viewerId, itemId, out _);

    /// <summary>Marks a request for a stream as open until the returned handle is disposed, and says whether it began a new stream.</summary>
    /// <param name="peerKey">The linking server's key.</param>
    /// <param name="viewerId">The opaque ID of the viewer streaming.</param>
    /// <param name="itemId">The item streamed.</param>
    /// <param name="started">Whether no stream of this item was running for this server and viewer, so this request began one.</param>
    /// <returns>Ends the request when disposed.</returns>
    public IDisposable Open(string peerKey, string viewerId, Guid itemId, out bool started)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        ArgumentNullException.ThrowIfNull(viewerId);
        var key = (peerKey.ToUpperInvariant(), viewerId, itemId);
        lock (_lock)
        {
            started = !_streams.TryGetValue(key, out var stream);
            if (stream is null)
            {
                stream = new Stream();
                _streams[key] = stream;
            }

            stream.Open++;
            stream.LastSeen = _now();
        }

        return new Handle(this, key);
    }

    /// <summary>
    /// Opens a request for a stream, or returns null when a limit is reached and the stream is not already
    /// running. The check and the open share one lock, so two first requests cannot both slip under a limit.
    /// </summary>
    /// <param name="peerKey">The calling server's entry key.</param>
    /// <param name="viewerId">The opaque ID of the viewer streaming.</param>
    /// <param name="itemId">The item streamed.</param>
    /// <param name="maxForPeer">The calling server's limit, or 0 for none.</param>
    /// <param name="maxForViewer">The limit for one viewer on that server, or 0 for none.</param>
    /// <returns>The handle, or null.</returns>
    public IDisposable? TryOpen(string peerKey, string viewerId, Guid itemId, int maxForPeer, int maxForViewer)
        => TryOpen(peerKey, viewerId, itemId, maxForPeer, maxForViewer, out _);

    /// <summary>
    /// Opens a request for a stream as <see cref="TryOpen(string, string, Guid, int, int)"/> does, and says whether it began a new stream.
    /// </summary>
    /// <param name="peerKey">The calling server's entry key.</param>
    /// <param name="viewerId">The opaque ID of the viewer streaming.</param>
    /// <param name="itemId">The item streamed.</param>
    /// <param name="maxForPeer">The calling server's limit, or 0 for none.</param>
    /// <param name="maxForViewer">The limit for one viewer on that server, or 0 for none.</param>
    /// <param name="started">Whether this request began a stream that was not already running.</param>
    /// <returns>The handle, or null.</returns>
    public IDisposable? TryOpen(string peerKey, string viewerId, Guid itemId, int maxForPeer, int maxForViewer, out bool started)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        ArgumentNullException.ThrowIfNull(viewerId);
        var peer = peerKey.ToUpperInvariant();
        started = false;
        lock (_lock)
        {
            Prune();
            if (!_streams.ContainsKey((peer, viewerId, itemId))
                && ((maxForPeer > 0 && _streams.Keys.Count(k => k.Peer == peer) >= maxForPeer)
                    || (maxForViewer > 0 && _streams.Keys.Count(k => k.Peer == peer && k.Viewer == viewerId) >= maxForViewer)))
            {
                return null;
            }

            return Open(peerKey, viewerId, itemId, out started);
        }
    }

    /// <summary>
    /// Charges bytes of a file to the calling server's probe allowance for it. A probe is served
    /// without a viewer, a stream count, or a speed, so the allowance is what keeps the probe flag from
    /// being a way to copy whole files past every limit.
    /// </summary>
    /// <param name="peerKey">The calling server's entry key.</param>
    /// <param name="itemId">The file probed.</param>
    /// <param name="bytes">The bytes about to be sent, or 0 to ask whether any are left.</param>
    /// <returns><c>true</c> while the allowance holds.</returns>
    public bool TakeProbe(string peerKey, Guid itemId, int bytes)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        var key = (peerKey.ToUpperInvariant(), itemId);
        var now = _now();
        lock (_lock)
        {
            if (_probes.Count > 4096)
            {
                foreach (var old in _probes.Where(p => now - p.Value.Since > ProbeWindow).Select(p => p.Key).ToList())
                {
                    _probes.Remove(old);
                }
            }

            if (!_probes.TryGetValue(key, out var spent) || now - spent.Since > ProbeWindow)
            {
                spent = (now, 0);
            }

            if (spent.Spent >= ProbeAllowance)
            {
                return false;
            }

            _probes[key] = (spent.Since, spent.Spent + bytes);
            return true;
        }
    }

    /// <summary>
    /// Opens a download into the calling server's link cache, or returns null when it already holds
    /// <see cref="MaxFillsPerPeer"/>.
    /// </summary>
    /// <param name="peerKey">The calling server's entry key.</param>
    /// <returns>The handle that ends the download when disposed, or null.</returns>
    public IDisposable? TryOpenFill(string peerKey)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        var peer = peerKey.ToUpperInvariant();
        lock (_lock)
        {
            _fills.TryGetValue(peer, out var open);
            if (open >= MaxFillsPerPeer)
            {
                return null;
            }

            _fills[peer] = open + 1;
        }

        return new FillHandle(this, peer);
    }

    /// <summary>
    /// The speed everything sent to one server for one viewer shares, whether every request of a stream or
    /// the downloads into that server's link cache. A limit so holds for the viewer as a whole, not for each request.
    /// </summary>
    /// <param name="peerKey">The calling server's entry key.</param>
    /// <param name="viewerId">The opaque ID of the viewer, or null for none.</param>
    /// <param name="fill">Whether this is a cache download, which has a speed of its own beside the viewer's streams.</param>
    /// <param name="bytesPerSecond">The rate now.</param>
    /// <returns>The shared speed.</returns>
    public SpeedBucket SpeedFor(string peerKey, string? viewerId, bool fill, long bytesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        var key = peerKey.ToUpperInvariant() + "|" + (viewerId ?? string.Empty) + (fill ? "|fill" : string.Empty);
        lock (_lock)
        {
            if (_speeds.Count > 256)
            {
                var idle = Stopwatch.GetElapsedTime(0) - TimeSpan.FromMinutes(10);
                foreach (var old in _speeds.Where(p => p.Value.LastUsed < idle).Select(p => p.Key).ToList())
                {
                    _speeds.Remove(old);
                }
            }

            if (_speeds.TryGetValue(key, out var bucket))
            {
                bucket.SetRate(bytesPerSecond);
                return bucket;
            }

            return _speeds[key] = new SpeedBucket(bytesPerSecond, StreamCaps.BurstSeconds);
        }
    }

    /// <summary>Whether this viewer already streams this item from that server, so a new request is not a new stream.</summary>
    /// <param name="peerKey">The linking server's key.</param>
    /// <param name="viewerId">The opaque ID of the viewer streaming.</param>
    /// <param name="itemId">The item streamed.</param>
    /// <returns><c>true</c> when the stream is already open.</returns>
    public bool IsActive(string peerKey, string viewerId, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        lock (_lock)
        {
            Prune();
            return _streams.ContainsKey((peerKey.ToUpperInvariant(), viewerId, itemId));
        }
    }

    /// <summary>Counts the streams one linking server holds.</summary>
    /// <param name="peerKey">The linking server's key.</param>
    /// <returns>The number of streams.</returns>
    public int CountForPeer(string peerKey)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        var peer = peerKey.ToUpperInvariant();
        lock (_lock)
        {
            Prune();
            return _streams.Keys.Count(k => k.Peer == peer);
        }
    }

    /// <summary>Counts every stream this server is serving, to any linking server.</summary>
    /// <returns>The number of streams.</returns>
    public int Count()
    {
        lock (_lock)
        {
            Prune();
            return _streams.Count;
        }
    }

    /// <summary>Counts the streams one viewer on a linking server holds.</summary>
    /// <param name="peerKey">The linking server's key.</param>
    /// <param name="viewerId">The opaque ID of the viewer whose streams are counted.</param>
    /// <returns>The number of streams.</returns>
    public int CountForViewer(string peerKey, string viewerId)
    {
        ArgumentNullException.ThrowIfNull(peerKey);
        var peer = peerKey.ToUpperInvariant();
        lock (_lock)
        {
            Prune();
            return _streams.Keys.Count(k => k.Peer == peer && k.Viewer == viewerId);
        }
    }

    /// <summary>Ends one request of a stream, which then lingers before it stops counting.</summary>
    private void Close((string, string, Guid) key)
    {
        lock (_lock)
        {
            if (_streams.TryGetValue(key, out var stream))
            {
                stream.Open = Math.Max(0, stream.Open - 1);
                stream.LastSeen = _now();
            }
        }
    }

    /// <summary>Drops streams with no open request whose linger has run out.</summary>
    private void Prune()
    {
        var cutoff = _now() - Linger;
        foreach (var key in _streams.Where(p => p.Value.Open == 0 && p.Value.LastSeen < cutoff).Select(p => p.Key).ToList())
        {
            _streams.Remove(key);
        }
    }

    /// <summary>Ends one link cache download when disposed.</summary>
    private sealed class FillHandle : IDisposable
    {
        private readonly LinkSessions _owner;
        private readonly string _peer;
        private bool _disposed;

        public FillHandle(LinkSessions owner, string peer)
        {
            _owner = owner;
            _peer = peer;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (_owner._lock)
            {
                if (_owner._fills.TryGetValue(_peer, out var open))
                {
                    if (open <= 1)
                    {
                        _owner._fills.Remove(_peer);
                    }
                    else
                    {
                        _owner._fills[_peer] = open - 1;
                    }
                }
            }
        }
    }

    /// <summary>One stream's open requests and when it was last seen.</summary>
    private sealed class Stream
    {
        public int Open { get; set; }

        public DateTime LastSeen { get; set; }
    }

    /// <summary>Ends one request of a stream when disposed.</summary>
    private sealed class Handle : IDisposable
    {
        private readonly LinkSessions _owner;
        private readonly (string, string, Guid) _key;
        private bool _disposed;

        public Handle(LinkSessions owner, (string, string, Guid) key)
        {
            _owner = owner;
            _key = key;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _owner.Close(_key);
            }
        }
    }
}
