using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// What the settings page learns about a connected server entry before its Direction is relied on.
/// </summary>
public class PeerCheckResult
{
    /// <summary>Gets or sets a value indicating whether the server answered at all.</summary>
    public bool Reachable { get; set; }

    /// <summary>Gets or sets the server's name.</summary>
    public string? ServerName { get; set; }

    /// <summary>Gets or sets the server's id.</summary>
    public string? ServerId { get; set; }

    /// <summary>Gets or sets a value indicating whether Zooid is installed there.</summary>
    public bool HasPlugin { get; set; }

    /// <summary>Gets or sets its Zooid version.</summary>
    public string? PluginVersion { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether its Zooid and this one speak protocols that do not
    /// overlap, so neither takes the other's changes until one is updated.
    /// </summary>
    public bool Incompatible { get; set; }

    /// <summary>Gets or sets the kinds the peer applies, by name, or null when it is too old to say.</summary>
    public List<string>? Accepts { get; set; }

    /// <summary>Gets or sets how many seconds the peer's clock differs from this server's, when it could be read.</summary>
    public int ClockSkewSeconds { get; set; }

    /// <summary>Gets or sets a short verdict for the page, shown above the details.</summary>
    public string Headline { get; set; } = string.Empty;

    /// <summary>Gets or sets what was learned, one line each. Empty when the check ended before the server could be judged.</summary>
    public List<PeerCheckDetail> Details { get; set; } = new();

    /// <summary>Gets or sets the whole answer as sentences.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Gets or sets how the page shows the message: ok, warn, or error.</summary>
    public string Severity { get; set; } = "error";
}
