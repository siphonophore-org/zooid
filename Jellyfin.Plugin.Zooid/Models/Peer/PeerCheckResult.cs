namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// Whether a connected server entry answers and runs Zooid, for the dashboard's health bar.
/// </summary>
public class PeerCheckResult
{
    /// <summary>Gets or sets a value indicating whether the server answered at all.</summary>
    public bool Reachable { get; set; }

    /// <summary>Gets or sets a value indicating whether Zooid is installed there.</summary>
    public bool HasPlugin { get; set; }
}
