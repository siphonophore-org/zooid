namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>One playback report for a link, from the server that holds the link to the source.</summary>
public class PeerPlaybackReport
{
    /// <summary>Gets or sets the reporting server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets what happened.</summary>
    public LinkPlaybackEvent Event { get; set; }

    /// <summary>Gets or sets the source's id of the item.</summary>
    public string ItemId { get; set; } = string.Empty;

    /// <summary>Gets or sets the opaque ID the reporting server gives the viewer, which never names them.</summary>
    public string? ViewerId { get; set; }

    /// <summary>Gets or sets the reporting server's session id, so each viewer there is a session of its own here.</summary>
    public string SessionKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the reporting server's play session id.</summary>
    public string? PlaySessionId { get; set; }

    /// <summary>Gets or sets the position, in ticks.</summary>
    public long? PositionTicks { get; set; }

    /// <summary>Gets or sets a value indicating whether playback is paused.</summary>
    public bool IsPaused { get; set; }

    /// <summary>Gets or sets how the client plays it: DirectPlay, DirectStream, or Transcode.</summary>
    public string? PlayMethod { get; set; }

    /// <summary>Gets or sets the kind of client playing it on the reporting server, such as Android TV.</summary>
    public string? ClientType { get; set; }
}
