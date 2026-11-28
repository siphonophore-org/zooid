using System;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One file in the pool cache.
/// </summary>
public sealed class PoolEntry
{
    /// <summary>Gets or sets the file's File ID.</summary>
    public string FileId { get; set; } = string.Empty;

    /// <summary>Gets or sets the title it belongs to.</summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>Gets or sets the server it was filled from, the source whose item it is.</summary>
    public string FromServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the item's ID on that source.</summary>
    public string SourceItemId { get; set; } = string.Empty;

    /// <summary>Gets or sets its size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Gets or sets the file's extension, such as .mkv.</summary>
    public string Extension { get; set; } = string.Empty;

    /// <summary>Gets or sets when it was filled, in UTC.</summary>
    public DateTime FilledUtc { get; set; }

    /// <summary>Gets or sets when it was last read, in UTC.</summary>
    public DateTime? LastReadUtc { get; set; }

    /// <summary>Gets or sets its title's score in the last plan, from 0 to 1. The lowest goes first when room is needed.</summary>
    public double Score { get; set; }

    /// <summary>Gets or sets why its title is held.</summary>
    public PoolReason Reason { get; set; }
}
