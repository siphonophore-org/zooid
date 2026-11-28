using System;

namespace Jellyfin.Plugin.Zooid.Models.Export;

/// <summary>
/// One user's history for one item.
/// </summary>
public sealed class ExportedHistory
{
    /// <summary>Gets or sets what the item is, so it can be found on another server.</summary>
    public ExportedItemKey Item { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the user played it.</summary>
    public bool Played { get; set; }

    /// <summary>Gets or sets where the user stopped, in ticks.</summary>
    public long PositionTicks { get; set; }

    /// <summary>Gets or sets how many times the user played it.</summary>
    public int PlayCount { get; set; }

    /// <summary>Gets or sets when the user last played it, in UTC.</summary>
    public DateTime? LastPlayedUtc { get; set; }

    /// <summary>Gets or sets a value indicating whether it is a favorite.</summary>
    public bool Favorite { get; set; }
}
