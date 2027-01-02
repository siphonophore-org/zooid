namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>A container a video can be in. Files are converted into the first two only.</summary>
public enum ConversionContainer
{
    /// <summary>MP4, which cannot hold image subtitles.</summary>
    Mp4 = 0,

    /// <summary>Matroska, which holds every subtitle and codec.</summary>
    Mkv = 1,

    /// <summary>WebM.</summary>
    Webm = 2,

    /// <summary>QuickTime.</summary>
    Mov = 3,

    /// <summary>MPEG transport stream, as recordings use.</summary>
    Ts = 4,

    /// <summary>AVI.</summary>
    Avi = 5
}
