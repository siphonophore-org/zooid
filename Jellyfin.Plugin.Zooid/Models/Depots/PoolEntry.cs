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

    /// <summary>Gets or sets the server it was filled from.</summary>
    public string FromServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets its size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Gets or sets the file's extension, such as .mkv.</summary>
    public string Extension { get; set; } = string.Empty;

    /// <summary>Gets or sets when it was filled, in UTC.</summary>
    public DateTime FilledUtc { get; set; }

    /// <summary>Gets or sets when it was last read, in UTC.</summary>
    public DateTime? LastReadUtc { get; set; }
}
