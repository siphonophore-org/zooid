using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>Asks the servers that hold a link's file whether a user here may play it.</summary>
public interface ILinkAccess
{
    /// <summary>
    /// Asks the link's own server, then the others that hold the same file, until one allows it.
    /// A null user is this server's own media probe.
    /// </summary>
    /// <param name="link">The link to find a route for.</param>
    /// <param name="userId">The user here, or null for the probe.</param>
    /// <param name="skip">Server entries not to ask, such as one that just failed.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>The route to stream from, or why none would.</returns>
    Task<LinkChoice> ChooseAsync(LinkEntry link, Guid? userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the same servers as <see cref="ChooseAsync"/> whether a user here may download the file, which
    /// also needs download permission on the server that sends it.
    /// </summary>
    /// <param name="link">The link to find a route for.</param>
    /// <param name="userId">The user here who downloads it.</param>
    /// <param name="skip">Server entries not to ask, such as one that just failed.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>The route to download from, or why none would.</returns>
    Task<LinkChoice> ChooseForDownloadAsync(LinkEntry link, Guid userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken);

    /// <summary>
    /// Asks every server that could stream a link what it would stream for a user who wants it converted: a converted copy it holds, the original converted while it plays, or the original.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="userId">The user here.</param>
    /// <param name="wish">The wanted format.</param>
    /// <param name="original">What is inside the link's original, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>What the servers that answered would stream, best first.</returns>
    Task<IReadOnlyList<Models.Links.LinkOffer>> CompareAsync(LinkEntry link, Guid userId, Models.Conversion.ConversionWish wish, Conversion.ConversionSource? original, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<Models.Links.LinkOffer>>(Array.Empty<Models.Links.LinkOffer>());

    /// <summary>
    /// Whether a server's last answer allowed compatibility mode for this server, so its links stream for clients
    /// that send no token. A server that has not allowed a play yet does not allow it.
    /// </summary>
    /// <param name="serverKey">The key of the server entry.</param>
    /// <returns><c>true</c> when the server allows it.</returns>
    bool AllowsCompatibility(string serverKey) => false;
}
