namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// Names a saved server entry to check or to list what it offers.
/// </summary>
public class TestConnectionRequest
{
    /// <summary>Gets or sets the key of the saved server entry.</summary>
    public string? ServerKey { get; set; }
}
