namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A codec a video can be in. Files are converted to the first three only.</summary>
public enum ConversionVideoCodec
{
    /// <summary>AVC, also called H.264.</summary>
    Avc = 0,

    /// <summary>HEVC, also called H.265.</summary>
    Hevc = 1,

    /// <summary>AV1.</summary>
    Av1 = 2,

    /// <summary>VP9.</summary>
    Vp9 = 3,

    /// <summary>MPEG-2, as DVDs use.</summary>
    Mpeg2 = 4,

    /// <summary>VC-1, as older Blu-rays use.</summary>
    Vc1 = 5
}
