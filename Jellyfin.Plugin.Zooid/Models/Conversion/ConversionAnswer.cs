namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A source's answer to a request for a converted download.</summary>
public sealed class ConversionAnswer
{
    /// <summary>Gets or sets how far the conversion is.</summary>
    public ConversionState State { get; set; }

    /// <summary>Gets or sets the id the converted file is downloaded by, or null when there is none.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the converted file's size in bytes, once it is ready.</summary>
    public long Size { get; set; }

    /// <summary>Gets or sets the size of the original the file was converted from.</summary>
    public long SourceSize { get; set; }

    /// <summary>Gets or sets the converted file's extension, with its dot.</summary>
    public string? Extension { get; set; }

    /// <summary>Gets or sets the share converted so far, from 0 to 1.</summary>
    public double Progress { get; set; }

    /// <summary>Gets or sets why the conversion failed, as kept text.</summary>
    public string? Reason { get; set; }
}
