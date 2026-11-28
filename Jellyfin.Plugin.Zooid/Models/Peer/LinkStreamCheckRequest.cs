namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>Asks a source whether a viewer on the asking server may stream one of its files through a link.</summary>
public class LinkStreamCheckRequest
{
    /// <summary>Gets or sets the asking server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the source's id of the item. Empty when the item is named by <see cref="Path"/>.</summary>
    public string ItemId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file's path on the source, for a server that holds no row for it: a link from
    /// another server falling back to this one, which holds the same file.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Gets or sets a value indicating whether this is the asking server's media probe, with no viewer.</summary>
    public bool Probe { get; set; }

    /// <summary>Gets or sets the opaque ID the asking server gives the viewer, which never names them.</summary>
    public string? ViewerId { get; set; }

    /// <summary>Gets or sets a value indicating whether the viewer is downloading the file, which also needs download permission on the source.</summary>
    public bool Download { get; set; }
}
