namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One source's vouch that the caller is its connection, as a holdings request carries it.
/// </summary>
public sealed class HoldingsVouch
{
    /// <summary>Gets or sets the server ID of the source that signed the vouch.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the vouch, as the source gave it.</summary>
    public string Vouch { get; set; } = string.Empty;
}
