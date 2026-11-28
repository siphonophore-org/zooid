namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>What was removed when a connection was cut.</summary>
public class ServerRowsRemoved
{
    /// <summary>Gets or sets the content rows removed.</summary>
    public int Content { get; set; }

    /// <summary>Gets or sets the metadata rows removed.</summary>
    public int Metadata { get; set; }

    /// <summary>Gets or sets the people rows removed.</summary>
    public int People { get; set; }

    /// <summary>Gets or sets the queued hints removed.</summary>
    public int Hints { get; set; }
}
