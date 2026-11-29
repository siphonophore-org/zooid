using System;
using System.IO;
using Siphonophore.Stolon;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Decides on the source whether a connection may stream one of its files through a link. The file must sit in a
/// library offered to that connection, and when the connection has a Plays as user, that user must be able to play it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class LinkPolicy
{
    /// <summary>The client name Zooid reports link playback under, so its sessions are not counted twice.</summary>
    public const string ClientName = "Zooid";

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly CatalogService _catalog;
    private readonly LinkSessions _sessions;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkPolicy"/> class.
    /// </summary>
    /// <param name="libraryManager">Finds the item a stream asks for.</param>
    /// <param name="userManager">Finds the Plays as user.</param>
    /// <param name="catalog">Knows which libraries each connection is offered, and its Plays as user.</param>
    /// <param name="sessions">Counts the link streams this server is serving.</param>
    public LinkPolicy(ILibraryManager libraryManager, IUserManager userManager, CatalogService catalog, LinkSessions sessions)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(userManager);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(sessions);
        _libraryManager = libraryManager;
        _userManager = userManager;
        _catalog = catalog;
        _sessions = sessions;
    }

    /// <summary>
    /// Decides on one stream. A probe has no viewer, so it is not counted and needs no play right.
    /// </summary>
    /// <param name="peer">The calling connection's entry here.</param>
    /// <param name="itemId">This server's ID of the item.</param>
    /// <param name="viewerId">The opaque ID the calling server gives its viewer, or null for a probe.</param>
    /// <param name="probe">Whether this is the calling server's media probe.</param>
    /// <param name="watching">Whether someone is watching, since a download into the calling server's link cache is exempt from the stream limits.</param>
    /// <param name="download">Whether the viewer is downloading the file, which also needs the Plays as user's download right.</param>
    /// <returns>The verdict, which names the item and the viewer when it allows the stream.</returns>
    public LinkVerdict Check(SourceServer peer, Guid itemId, string? viewerId, bool probe, bool watching = true, bool download = false)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (!peer.OffersLinks)
        {
            return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkNotAllowedFor, peer.DisplayName));
        }

        if (download && probe)
        {
            return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkProbeNoDownload));
        }

        var item = _libraryManager.GetItemById(itemId);
        if (item is null || item is Folder || string.IsNullOrEmpty(item.Path) || !File.Exists(item.Path))
        {
            return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkFileGoneFromSource));
        }

        // Following a link here would chain one server's stream through another.
        if (item.Path.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase))
        {
            return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkIsLinkOnSource));
        }

        if (!_catalog.IsOffered(peer, item.Id))
        {
            return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkLibraryNotOffered));
        }

        var playsAs = _catalog.PlaysAsId(peer);
        var user = playsAs is { } userId ? _userManager.GetUserById(userId) : null;
        if (playsAs is not null)
        {
            if (user is null || user.HasPermission(PermissionKind.IsDisabled))
            {
                return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkAccountMissing));
            }

            if (!item.IsVisible(user))
            {
                return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkAccountCannotSee));
            }
        }

        if (probe)
        {
            return new LinkVerdict(true, null, item, null);
        }

        if (string.IsNullOrEmpty(viewerId) || viewerId.Length > LinkViewer.Length * 2)
        {
            return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkNoViewer));
        }

        if (user is not null)
        {
            if (!user.HasPermission(PermissionKind.EnableMediaPlayback))
            {
                return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkAccountMayNotPlay));
            }

            if (download && !user.HasPermission(PermissionKind.EnableContentDownloading))
            {
                return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkAccountMayNotDownload));
            }

            if (peer.LinkHonorBitrateLimit
                && user.RemoteClientBitrateLimit is > 0 and var limit
                && item.TotalBitrate is > 0 and var bitrate
                && bitrate > limit)
            {
                return LinkVerdict.Refuse(ReasonText.Of(TranslationKeys.LinkBitrateAbove, (limit / 1_000_000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        // A running stream is not a new one, so seeking never trips a limit.
        if (watching && !_sessions.IsActive(peer.Key, viewerId, item.Id))
        {
            if (peer.LinkMaxStreams > 0 && _sessions.CountForPeer(peer.Key) >= peer.LinkMaxStreams)
            {
                return LinkVerdict.Refuse(peer.LinkMaxStreams == 1 ? ReasonText.Of(TranslationKeys.LinkStreamInUseOne) : ReasonText.Of(TranslationKeys.LinkStreamsInUse, peer.LinkMaxStreams));
            }
        }

        return new LinkVerdict(true, null, item, viewerId);
    }
}
