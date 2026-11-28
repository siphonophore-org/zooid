using System;
using System.Globalization;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Names a viewer here to the server a link streams from, without telling it who they are.
/// </summary>
public static class LinkViewer
{
    /// <summary>The length of a viewer ID.</summary>
    public const int Length = 32;

    /// <summary>
    /// Makes the opaque ID a user here streams under from one connection, a hash of their ID salted with that connection.
    /// </summary>
    /// <param name="server">The connection the link streams from.</param>
    /// <param name="userId">The user here, or null for this server's own media probe.</param>
    /// <returns>The viewer ID, or null when there is no user.</returns>
    public static string? IdFor(SourceServer server, Guid? userId)
    {
        ArgumentNullException.ThrowIfNull(server);
        return userId is { } user && user != Guid.Empty
            ? HashUtilities.Sha256Hex(server.PeerId + "|" + user.ToString("N", CultureInfo.InvariantCulture), Length)
            : null;
    }
}
