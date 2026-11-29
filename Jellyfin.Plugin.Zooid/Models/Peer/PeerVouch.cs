namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// A source's answer to whether a server is one of its connections, so a holder names that source's titles only to the source's own connections.
/// </summary>
public class PeerVouch
{
    /// <summary>Gets or sets a value indicating whether the server is an accepted connection that is on.</summary>
    public bool Connected { get; set; }
}
