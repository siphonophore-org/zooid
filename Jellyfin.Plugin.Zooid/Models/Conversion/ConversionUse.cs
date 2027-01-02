namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>What this server asks its sources to convert.</summary>
public enum ConversionUse
{
    /// <summary>Files that are downloaded.</summary>
    Downloads,

    /// <summary>Videos that are streamed through links.</summary>
    Streams,

    /// <summary>Downloads and streams.</summary>
    Both
}
