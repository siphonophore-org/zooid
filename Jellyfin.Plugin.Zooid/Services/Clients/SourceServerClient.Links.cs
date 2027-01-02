using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Sdk.Generated.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Gives each item read from a peer that is one of the peer's links the path its copy would have, so callers match the file the link stands in for.
/// Only a <c>.strm</c> the peer lists as a link is changed, and the list is read once a <c>.strm</c> turns up.
/// </summary>
public partial class SourceServerClient
{
    private readonly SemaphoreSlim _peerLinksLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, byte> _peerLinkIds = new();
    private Dictionary<string, string>? _peerLinks;
    private DateTime _peerLinksFailedAt;

    /// <summary>
    /// How long a failed read of the peer's links is trusted before asking again.
    /// </summary>
    private static readonly TimeSpan PeerLinksRetry = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Tells whether an item read from the peer is one of the peer's links, and so not a file to copy.
    /// </summary>
    /// <param name="itemId">The peer's id of the item.</param>
    /// <returns><c>true</c> for a link.</returns>
    public bool IsPeerLink(Guid? itemId) => itemId is { } id && _peerLinkIds.ContainsKey(id);

    /// <summary>
    /// Applies the peer's links to a page of items and returns the same page.
    /// </summary>
    private async Task<BaseItemDtoQueryResult?> WithPeerLinksAsync(BaseItemDtoQueryResult? result, CancellationToken cancellationToken)
    {
        await ApplyPeerLinksAsync(result?.Items, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Replaces the path of each item that is one of the peer's links with the path its copy would have.
    /// </summary>
    private async Task ApplyPeerLinksAsync(IEnumerable<BaseItemDto>? items, CancellationToken cancellationToken)
    {
        var shortcuts = items?.Where(item => item?.Path?.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (shortcuts is not { Count: > 0 })
        {
            return;
        }

        var links = await PeerLinksAsync(cancellationToken).ConfigureAwait(false);
        foreach (var item in shortcuts)
        {
            if (links.TryGetValue(item.Path!, out var copied))
            {
                item.Path = copied;
                if (item.Id is { } id)
                {
                    _peerLinkIds[id] = 0;
                }
            }
        }
    }

    private readonly SemaphoreSlim _peerCopiesLock = new(1, 1);
    private Dictionary<string, Models.Peer.PeerCopy>? _peerCopies;
    private Dictionary<string, Models.Peer.PeerCopy>? _peerCopiesByOriginal;

    /// <summary>Gets how busy the peer was when its copies were read, or null when it did not say.</summary>
    public Models.Peer.PeerLoad? PeerLoad { get; private set; }

    /// <summary>Gets how the peer rated this server when its copies were read.</summary>
    public Models.Configuration.ReaderRating PeerRating { get; private set; } = Models.Configuration.ReaderRating.Medium;

    /// <summary>
    /// Gets the copy the peer holds of the original that would sit at a path there, whether converted or not.
    /// A converted copy that was passed on is found by its name, so the caller checks its origin and its original's size.
    /// </summary>
    /// <param name="originalPath">The original's path on the peer.</param>
    /// <param name="cancellationToken">Cancels the read of the peer's copies.</param>
    /// <returns>The copy, or null when it holds none.</returns>
    public async Task<Models.Peer.PeerCopy?> CopyOfAsync(string originalPath, CancellationToken cancellationToken)
    {
        // The lookup by path reads the list on first use.
        var there = await CopyAtAsync(originalPath, cancellationToken).ConfigureAwait(false);
        return _peerCopiesByOriginal?.GetValueOrDefault(originalPath)
            ?? _peerCopiesByOriginal?.GetValueOrDefault(Links.LinkPaths.StemOf(originalPath))
            ?? (there?.Converted == true ? null : there);
    }

    /// <summary>
    /// Gives each item that is a converted copy on the peer the path of its original, so it matches this server's file by name.
    /// A content scan reads the real paths, since it downloads the files.
    /// </summary>
    /// <param name="items">The items, as read from the peer.</param>
    /// <param name="cancellationToken">Cancels the read of the peer's copies.</param>
    /// <returns>A task that completes when the paths are set.</returns>
    public async Task UseOriginalPathsAsync(IEnumerable<BaseItemDto>? items, CancellationToken cancellationToken)
    {
        foreach (var item in items ?? Enumerable.Empty<BaseItemDto>())
        {
            if (item.IsFolder != true && (await CopyAtAsync(item.Path, cancellationToken).ConfigureAwait(false))?.OriginalPath is { Length: > 0 } original)
            {
                item.Path = original;
            }
        }
    }

    /// <summary>
    /// Gets the origin of a file on the peer, reading the peer's copies once for this client.
    /// A failed read throws, since a file of unknown origin cannot be told from the peer's own.
    /// </summary>
    /// <param name="peerPath">The file's path on the peer.</param>
    /// <param name="cancellationToken">Cancels the read of the peer's copies.</param>
    /// <returns>The origin server's id, or null for the peer's own file or a peer with no copies route.</returns>
    public virtual async Task<string?> OriginOfAsync(string? peerPath, CancellationToken cancellationToken)
        => (await CopyAtAsync(peerPath, cancellationToken).ConfigureAwait(false))?.OriginServerId;

    /// <summary>
    /// Gets what the peer says about a copy it holds, under the same rules as <see cref="OriginOfAsync"/>.
    /// </summary>
    /// <param name="peerPath">The file's path on the peer.</param>
    /// <param name="cancellationToken">Cancels the read of the peer's copies.</param>
    /// <returns>The copy, or null for the peer's own file.</returns>
    public async Task<Models.Peer.PeerCopy?> CopyAtAsync(string? peerPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(peerPath))
        {
            return null;
        }

        if (_peerCopies is null)
        {
            await _peerCopiesLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_peerCopies is null)
                {
                    var copies = new Dictionary<string, Models.Peer.PeerCopy>(StringComparer.OrdinalIgnoreCase);
                    var originals = new Dictionary<string, Models.Peer.PeerCopy>(StringComparer.Ordinal);
                    var answer = await GetPeerCopiesAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var copy in answer?.Copies ?? new List<Models.Peer.PeerCopy>())
                    {
                        if (!string.IsNullOrEmpty(copy.Path) && !string.IsNullOrEmpty(copy.OriginServerId))
                        {
                            copies[copy.Path] = copy;
                            if (copy.Converted)
                            {
                                // A copy passed on from another server has an original of the same name in a container the peer does not know.
                                originals[string.IsNullOrEmpty(copy.OriginalPath) ? Links.LinkPaths.StemOf(copy.Path) : copy.OriginalPath] = copy;
                            }
                        }
                    }

                    PeerLoad = answer?.Load;
                    PeerRating = answer?.ReaderRating ?? PeerRating;
                    _peerCopiesByOriginal = originals;
                    _peerCopies = copies;
                }
            }
            finally
            {
                _peerCopiesLock.Release();
            }
        }

        return _peerCopies.GetValueOrDefault(peerPath);
    }

    /// <summary>
    /// Gets the peer's links by link path, reading them once and asking again a minute after a failed read.
    /// </summary>
    private async Task<Dictionary<string, string>> PeerLinksAsync(CancellationToken cancellationToken)
    {
        if (_peerLinks is { } known)
        {
            return known;
        }

        await _peerLinksLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_peerLinks is null && DateTime.UtcNow - _peerLinksFailedAt >= PeerLinksRetry)
            {
                var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var link in (await GetPeerLinksAsync(cancellationToken).ConfigureAwait(false))?.Links ?? new List<Models.Peer.PeerLink>())
                    {
                        if (!string.IsNullOrEmpty(link.LinkPath) && !string.IsNullOrEmpty(link.CopiedPath))
                        {
                            links[link.LinkPath] = link.CopiedPath;
                        }
                    }
                }
                // A failed read is no answer, so nothing is kept and the peer is asked again.
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogDebug(ex, "Could not read the peer's links, so its .strm files wait until it answers");
                    _peerLinksFailedAt = DateTime.UtcNow;
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                _peerLinks = links;
            }

            return _peerLinks ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _peerLinksLock.Release();
        }
    }
}
