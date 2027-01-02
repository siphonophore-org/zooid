namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A format music and audiobooks can be in. Files are converted to the first four only.</summary>
public enum ConversionMusicFormat
{
    /// <summary>AAC in an M4A file.</summary>
    Aac = 0,

    /// <summary>MP3.</summary>
    Mp3 = 1,

    /// <summary>Opus.</summary>
    Opus = 2,

    /// <summary>FLAC. Only lossless music is converted to it, and lossy music stays as it is.</summary>
    Flac = 3,

    /// <summary>Apple Lossless.</summary>
    Alac = 4,

    /// <summary>Vorbis.</summary>
    Vorbis = 5
}
