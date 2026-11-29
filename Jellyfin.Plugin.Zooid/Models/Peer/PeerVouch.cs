namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// A source's signed vouch that the server asking is its connection, which that server shows a holder to read the source's titles.
/// </summary>
public class PeerVouch
{
    /// <summary>Gets or sets the vouch, as text.</summary>
    public string Vouch { get; set; } = string.Empty;
}
