namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// A part file kept when Monthly data ran out partway through a fill, so a fill in a later month picks up where it stopped.
/// </summary>
public sealed class PoolPart
{
    /// <summary>Gets or sets the File ID being filled, which names the part file.</summary>
    public string FileId { get; set; } = string.Empty;

    /// <summary>Gets or sets the title the file belongs to.</summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>Gets or sets the ID of the source the file comes from.</summary>
    public string FromServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the item's ID on that source.</summary>
    public string SourceItemId { get; set; } = string.Empty;

    /// <summary>Gets or sets the source's validator for the file, which the resumed read sends so a changed file starts over.</summary>
    public string Validator { get; set; } = string.Empty;
}
