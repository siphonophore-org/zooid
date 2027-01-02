namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A range of color and brightness a video can have.</summary>
public enum ConversionHdr
{
    /// <summary>No HDR. Anything can become SDR, so it is always taken.</summary>
    Sdr = 0,

    /// <summary>HDR10, and HDR10+, which plays as HDR10 everywhere.</summary>
    Hdr10 = 1,

    /// <summary>HLG.</summary>
    Hlg = 2,

    /// <summary>Dolby Vision, with or without another base.</summary>
    Dv = 3
}
