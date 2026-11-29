using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>What left a peer's library since a time, answered by <c>GET /Zooid/Peer/Changes</c>.</summary>
public class PeerChangesResponse
{
    /// <summary>Gets or sets the peer's ids of the media files removed since the time asked, without dashes.</summary>
    public List<string> RemovedItemIds { get; set; } = new();
}
