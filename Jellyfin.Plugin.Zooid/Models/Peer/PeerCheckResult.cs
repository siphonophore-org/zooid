namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// Whether a connected server entry answers, runs Zooid, and speaks a compatible protocol, for the dashboard's health bar.
/// </summary>
public class PeerCheckResult
{
    /// <summary>Gets or sets a value indicating whether the server answered at all.</summary>
    public bool Reachable { get; set; }

    /// <summary>Gets or sets a value indicating whether Zooid is installed there.</summary>
    public bool HasPlugin { get; set; }

    /// <summary>Gets or sets a value indicating whether Zooid is installed there and speaks a protocol this build can talk to.</summary>
    public bool Compatible { get; set; }
}
