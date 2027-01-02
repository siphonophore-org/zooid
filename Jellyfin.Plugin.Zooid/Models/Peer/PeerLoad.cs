namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>How busy a server is, so a caller can pick one with time for it.</summary>
public class PeerLoad
{
    /// <summary>Gets or sets how many link streams it serves to every server.</summary>
    public int Streams { get; set; }

    /// <summary>Gets or sets how many files it is converting or has waiting to be converted.</summary>
    public int Conversions { get; set; }

    /// <summary>Gets or sets the most Mbps it sends one of the caller's viewers, or 0 for no limit.</summary>
    public int StreamMbps { get; set; }

    /// <summary>Gets the work as one number.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Total => System.Math.Max(0, Streams) + System.Math.Max(0, Conversions);
}
