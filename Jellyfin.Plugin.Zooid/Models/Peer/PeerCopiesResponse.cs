using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>The copies a peer downloaded from other servers, answered by <c>GET /Zooid/Peer/Copies</c>.</summary>
public class PeerCopiesResponse
{
    /// <summary>Gets or sets the copies.</summary>
    public List<PeerCopy> Copies { get; set; } = new();

    /// <summary>Gets or sets how busy the peer is.</summary>
    public PeerLoad? Load { get; set; }

    /// <summary>Gets or sets how the peer rates the caller as a reader.</summary>
    public ReaderRating ReaderRating { get; set; } = ReaderRating.Medium;
}
