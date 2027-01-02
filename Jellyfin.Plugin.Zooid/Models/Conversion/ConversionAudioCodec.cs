namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A codec the sound of a video can be in. Sound is converted to the first five only.</summary>
public enum ConversionAudioCodec
{
    /// <summary>AAC.</summary>
    Aac = 0,

    /// <summary>Dolby Digital.</summary>
    Ac3 = 1,

    /// <summary>Dolby Digital Plus.</summary>
    Eac3 = 2,

    /// <summary>Opus.</summary>
    Opus = 3,

    /// <summary>FLAC. Only lossless sound is converted to it, and lossy sound stays as it is.</summary>
    Flac = 4,

    /// <summary>MP3.</summary>
    Mp3 = 5,

    /// <summary>DTS and DTS-HD.</summary>
    Dts = 6,

    /// <summary>Dolby TrueHD.</summary>
    Truehd = 7
}
