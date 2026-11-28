using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// What the Connections page shows: this server's identity, its connections, and everything waiting.
/// </summary>
public sealed class ConnectionsOverview
{
    /// <summary>Gets or sets this server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets this server's fingerprint.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Gets or sets the connections.</summary>
    public List<ConnectionRow> Connections { get; set; } = new();

    /// <summary>Gets or sets the joins and introductions waiting on the admin.</summary>
    public List<PendingRow> Pending { get; set; } = new();

    /// <summary>Gets or sets the open join codes, by ID and expiry.</summary>
    public List<CodeRow> Codes { get; set; } = new();

    /// <summary>Gets or sets the joins this server started that are still waiting.</summary>
    public List<OutgoingRow> Outgoing { get; set; } = new();

    /// <summary>Gets or sets the blocked server IDs.</summary>
    public List<string> Blocked { get; set; } = new();
}
