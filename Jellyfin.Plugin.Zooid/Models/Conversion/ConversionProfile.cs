namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>The format this server asks its sources to convert downloads to.</summary>
public enum ConversionProfile
{
    /// <summary>Files arrive as the source holds them.</summary>
    Original = 0,

    /// <summary>AVC video and AAC audio in MP4, with HDR tone mapped, which plays nearly everywhere.</summary>
    Compatible = 1,

    /// <summary>HEVC video and AC3 audio in MP4, with HDR10 and HLG kept and other HDR tone mapped.</summary>
    Modern = 2,

    /// <summary>AV1 video in MP4, with every kind of HDR kept and Dolby Vision as profile 10.</summary>
    Advanced = 3,

    /// <summary>Every choice made by hand.</summary>
    Custom = 4
}
