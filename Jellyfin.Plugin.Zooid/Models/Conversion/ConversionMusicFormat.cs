namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>The format music and audiobooks are converted to.</summary>
public enum ConversionMusicFormat
{
    /// <summary>Music arrives as the source holds it.</summary>
    Original = 0,

    /// <summary>AAC in an M4A file.</summary>
    Aac = 1,

    /// <summary>MP3.</summary>
    Mp3 = 2,

    /// <summary>Opus.</summary>
    Opus = 3,

    /// <summary>FLAC, for lossless music only.</summary>
    Flac = 4
}
