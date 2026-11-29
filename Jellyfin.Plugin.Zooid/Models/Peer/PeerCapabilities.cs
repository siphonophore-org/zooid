using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// What a peer server running Zooid is, so the caller can fail with a clear message when the
/// other side lacks the plugin or runs a different version.
/// </summary>
public class PeerCapabilities
{
    /// <summary>Gets or sets the peer's Jellyfin server id.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the peer's Zooid version.</summary>
    public string PluginVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the wire protocol the peer speaks. Null when the peer does not say, which is never compatible.
    /// </summary>
    public int? ProtocolVersion { get; set; }

    /// <summary>Gets or sets the oldest wire protocol the peer still speaks.</summary>
    public int? MinProtocolVersion { get; set; }

    /// <summary>
    /// Gets or sets the kinds of hint this server applies, by name: the modules that are on here. A
    /// sender only announces these kinds, so a module turned off on the receiver costs no traffic.
    /// </summary>
    public List<string> Accepts { get; set; } = new();

    /// <summary>
    /// Gets or sets the optional features this server offers, by name, such as <c>Link</c>. Kept apart
    /// from <see cref="Accepts"/>, which holds hint kinds only.
    /// </summary>
    public List<string> Features { get; set; } = new();
}
