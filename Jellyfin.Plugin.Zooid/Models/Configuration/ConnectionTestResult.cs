namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// The outcome of a connection test, with what the connected server reported about itself.
/// </summary>
public class ConnectionTestResult
{
    /// <summary>Gets or sets a value indicating whether the connected server answered.</summary>
    public bool Success { get; set; }

    /// <summary>Gets or sets the name the server reports.</summary>
    public string? ServerName { get; set; }

    /// <summary>Gets or sets the Jellyfin server id the server reports.</summary>
    public string? ServerId { get; set; }

    /// <summary>Gets or sets the reason the test failed, when it did.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Gets or sets the message shown to the user for this result.
    /// </summary>
    public string? Message { get; set; }
}
