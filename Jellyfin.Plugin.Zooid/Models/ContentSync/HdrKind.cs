namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// A video's dynamic range, from least to most.
/// </summary>
public enum HdrKind
{
    /// <summary>Standard dynamic range.</summary>
    Sdr = 0,

    /// <summary>HLG.</summary>
    Hlg = 1,

    /// <summary>HDR10 or HDR10+.</summary>
    Hdr10 = 2,

    /// <summary>Dolby Vision.</summary>
    DolbyVision = 3
}
