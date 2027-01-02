namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>Asks a source to stream a video in another format.</summary>
public sealed class ConvertedStreamRequest
{
    /// <summary>Gets or sets the format.</summary>
    public ConversionWish? Wish { get; set; }

    /// <summary>Gets or sets the opaque ID of the viewer.</summary>
    public string? ViewerId { get; set; }
}
