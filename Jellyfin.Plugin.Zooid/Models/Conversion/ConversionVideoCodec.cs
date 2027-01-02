namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A video codec a download can be converted to.</summary>
public enum ConversionVideoCodec
{
    /// <summary>AVC, also called H.264.</summary>
    Avc = 0,

    /// <summary>HEVC, also called H.265.</summary>
    Hevc = 1,

    /// <summary>AV1.</summary>
    Av1 = 2
}
