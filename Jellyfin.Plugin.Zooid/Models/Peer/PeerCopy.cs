namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>One downloaded copy on the peer, in the peer's own path.</summary>
public class PeerCopy
{
    /// <summary>Gets or sets where the file sits on the peer.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the id of the server the file first came from.</summary>
    public string OriginServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the file is a converted copy and not the original.</summary>
    public bool Converted { get; set; }

    /// <summary>Gets or sets where the original would sit on the peer, or null for a file that is the original or whose original is not known.</summary>
    public string? OriginalPath { get; set; }
}
