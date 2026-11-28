namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// A connected server asking this one whether it agrees to meet another of its connections.
/// </summary>
public sealed class IntroduceAsk
{
    /// <summary>Gets or sets the ID of the server to meet.</summary>
    public string ForServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets its name.</summary>
    public string ForName { get; set; } = string.Empty;
}
