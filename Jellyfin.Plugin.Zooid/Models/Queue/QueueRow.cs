using System;

namespace Jellyfin.Plugin.Zooid.Models.Queue;

/// <summary>
/// One row of the Change queue table: a local change still gathering, a hint owed to a connection, or a hint a
/// connection sent that waits to be applied here.
/// </summary>
public sealed class QueueRow
{
    /// <summary>The Destination of a hint applied on this server.</summary>
    public const string LocalDestination = "local";

    /// <summary>Gets or sets the row's key, unique in the table: its lane and its ID in that lane.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the lane: Gathering, Outbound, or Inbound.</summary>
    public string Lane { get; set; } = string.Empty;

    /// <summary>Gets or sets the row's ID in its lane's store, which Discard takes, or null for a change still gathering.</summary>
    public long? RowId { get; set; }

    /// <summary>Gets or sets the status: Gathering, Pending, Sent, Received, or Failed.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets the sync type the change belongs to.</summary>
    public HintKind Kind { get; set; }

    /// <summary>Gets or sets Jellyfin's title for the item, the person, or the file.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the second line, such as the episode, or null.</summary>
    public string? Subtitle { get; set; }

    /// <summary>Gets or sets the item's Jellyfin type, such as Movie or Episode, or null.</summary>
    public string? ItemType { get; set; }

    /// <summary>Gets or sets the item's ID on this server, for its image, or null.</summary>
    public string? ItemId { get; set; }

    /// <summary>Gets or sets the item's ID on the server that sent the hint, for its image, or null.</summary>
    public string? OriginItemId { get; set; }

    /// <summary>
    /// Gets or sets where the change goes: <see cref="LocalDestination"/> for a hint applied here, a connection's
    /// entry key for a hint owed to it, or empty for a change still gathering, which goes to every connection that takes it.
    /// </summary>
    public string Destination { get; set; } = string.Empty;

    /// <summary>Gets or sets the other server's entry key: where a hint goes, or where a received one came from.</summary>
    public string? PeerKey { get; set; }

    /// <summary>Gets or sets the other server's name here.</summary>
    public string? PeerName { get; set; }

    /// <summary>Gets or sets when the row last moved: the edit, the send, or the arrival.</summary>
    public DateTime? At { get; set; }

    /// <summary>Gets or sets when a change still gathering becomes hints.</summary>
    public DateTime? DueAt { get; set; }

    /// <summary>Gets or sets when a hint is tried again.</summary>
    public DateTime? NextAttempt { get; set; }

    /// <summary>Gets or sets how many times the hint was tried.</summary>
    public int Attempts { get; set; }

    /// <summary>Gets or sets why the last try failed, or why a received hint waits, or null.</summary>
    public string? LastError { get; set; }

    /// <summary>Gets or sets a value indicating whether the change was recorded by Zooid, false for one a metadata provider made.</summary>
    public bool Recorded { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a received hint waits for something it needs to arrive first.</summary>
    public bool Parked { get; set; }
}
