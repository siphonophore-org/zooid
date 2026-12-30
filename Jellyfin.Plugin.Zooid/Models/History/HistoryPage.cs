using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.History;

/// <summary>
/// One page of an offered user's history.
/// </summary>
public class HistoryPage
{
    /// <summary>Gets or sets the files. Files nobody touched are left out when reading everything.</summary>
    public List<HistoryEntry> Items { get; set; } = new();

    /// <summary>Gets or sets the number of the last change this page covers.</summary>
    public long LastChange { get; set; }

    /// <summary>Gets or sets where the next page starts when reading everything, or null at the end.</summary>
    public int? NextStartIndex { get; set; }

    /// <summary>Gets or sets a value indicating whether more changes follow this page.</summary>
    public bool More { get; set; }

    /// <summary>Gets or sets a value indicating whether history syncs with the caller, which takes Sync as this server's Direction for it.</summary>
    public bool TakesChanges { get; set; }
}
