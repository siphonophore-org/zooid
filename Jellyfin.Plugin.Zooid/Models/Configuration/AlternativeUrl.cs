namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// One more address for a server, tried after its Server URL.
/// </summary>
public class AlternativeUrl
{
    /// <summary>Gets or sets the address.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the address may be a private network address, such as a WireGuard IP.</summary>
    public bool AllowPrivateNetwork { get; set; }
}
