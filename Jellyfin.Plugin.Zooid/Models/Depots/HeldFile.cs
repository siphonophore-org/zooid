namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One file a holder keeps in its pool cache.
/// </summary>
public sealed class HeldFile
{
    /// <summary>Gets or sets the ID of the source whose item the file is.</summary>
    public string SourceServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the item's ID on that source.</summary>
    public string SourceItemId { get; set; } = string.Empty;

    /// <summary>Gets or sets the file's File ID.</summary>
    public string FileId { get; set; } = string.Empty;
}
