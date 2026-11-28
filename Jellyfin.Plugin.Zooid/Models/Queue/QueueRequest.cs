using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Queue;

/// <summary>A batch of hints offered to a peer.</summary>
public class QueueRequest
{
    /// <summary>Gets or sets the hints.</summary>
    public List<SyncHint> Items { get; set; } = new();
}
