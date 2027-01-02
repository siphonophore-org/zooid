using System;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Common;

namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// Tracks one media file's sync state, keyed by <see cref="SourceItemId"/>.
/// <see cref="PendingType"/> names the download, replacement, or deletion that waits for approval or is queued.
/// </summary>
public class SyncItem : SyncRecord
{
    /// <summary>
    /// Gets or sets the source library ID.
    /// </summary>
    public string SourceLibraryId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the local library ID.
    /// </summary>
    public string LocalLibraryId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the source server's item ID, natural key.
    /// </summary>
    public string SourceItemId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the source file path.
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the source file size in bytes, primary change-detection signal.
    /// </summary>
    public long SourceSize { get; set; }

    /// <summary>
    /// Gets or sets the source file's create date.
    /// </summary>
    public DateTime SourceCreateDate { get; set; }

    /// <summary>
    /// Gets or sets the local item's Jellyfin ID once resolved.
    /// </summary>
    public string? LocalItemId { get; set; }

    /// <summary>
    /// Gets or sets the local file path (translated from source via library mapping).
    /// </summary>
    public string? LocalPath { get; set; }

    /// <summary>
    /// Gets or sets the type of pending operation (Download / Replacement / Deletion).
    /// Null when the item is Synced or Errored.
    /// </summary>
    public PendingType? PendingType { get; set; }

    /// <summary>
    /// Gets or sets the comma-separated list of companion file names that
    /// were downloaded with this item (subtitles, NFO, etc.).
    /// </summary>
    public string? CompanionFiles { get; set; }

    /// <summary>Gets or sets why this copy in a Link mapping is a copy.</summary>
    public KeptReason Kept { get; set; }

    /// <summary>
    /// Gets or sets how the file is held here. A link row's <see cref="LocalPath"/> is the .strm, and its
    /// <see cref="SourcePath"/> keeps the source file's real path and extension.
    /// </summary>
    public StorageMode StorageMode { get; set; }

    /// <summary>
    /// Gets or sets the ID of the origin, the server this copy first came from.
    /// It is empty for a file that was already here when it was matched.
    /// </summary>
    public string? OriginServerId { get; set; }

    /// <summary>
    /// Gets or sets the size of the file here when it is a converted copy, or 0. <see cref="SourceSize"/> stays the size of the source's own file.
    /// </summary>
    public long ConvertedSize { get; set; }

    /// <summary>
    /// Gets or sets the size of the original a converted copy was made from, or 0 for a copy that was already converted on the server it came from.
    /// </summary>
    public long ConvertedFrom { get; set; }

    /// <summary>Gets or sets how the converted copy here was made, which travels on to every server that takes it, or null when it is not known.</summary>
    public ConversionRecord? Conversion { get; set; }

    /// <summary>Gets a value indicating whether the file here is a converted copy.</summary>
    public bool IsConverted => ConvertedSize > 0;

    /// <summary>Gets a value indicating whether the source converted its original for this server, and did not pass on a converted copy it holds.</summary>
    public bool ConvertedForHere => ConvertedSize > 0 && ConvertedFrom > 0;

    /// <summary>Gets the size the file here has, or will have when it is not a converted copy.</summary>
    public long SizeHere => ConvertedSize > 0 ? ConvertedSize : SourceSize;

    /// <summary>Forgets that the file here was a converted copy.</summary>
    public void ClearConversion()
    {
        ConvertedSize = 0;
        ConvertedFrom = 0;
        Conversion = null;
    }

    /// <summary>
    /// Gets a value indicating whether the row has work waiting, which Content reads from the status and <see cref="PendingType"/> and never from a hash.
    /// </summary>
    public override bool HasChanges
        => Status == SyncStatus.Queued
            || Status == SyncStatus.Deleting
            || (Status == SyncStatus.Pending && PendingType.HasValue);

    /// <summary>
    /// Records nothing, since a Content row holds no <see cref="SyncableValue{T}"/>.
    /// </summary>
    public override void MarkSynced()
    {
    }
}
