namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// How many bytes wait to sync.
/// </summary>
public class PendingSizeResponse
{
    /// <summary>
    /// Gets or sets the bytes waiting to sync, which is downloads plus replacements plus queued, less deletions.
    /// </summary>
    public long TotalPendingBytes { get; set; }
}
