namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>The container a video is converted into.</summary>
public enum ConversionContainer
{
    /// <summary>MP4, which holds text subtitles only.</summary>
    Mp4 = 0,

    /// <summary>Matroska, which holds every subtitle.</summary>
    Mkv = 1
}
