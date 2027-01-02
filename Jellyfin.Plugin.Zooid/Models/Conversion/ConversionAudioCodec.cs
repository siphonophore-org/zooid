namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>An audio codec the sound of a video can be converted to.</summary>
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

    /// <summary>FLAC, for lossless sound only. Lossy sound stays as it is.</summary>
    Flac = 4
}
