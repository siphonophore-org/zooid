namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>The format a server asks a source to convert a download to.</summary>
public sealed class ConversionWish
{
    /// <summary>Gets or sets a value indicating whether videos arrive as the source holds them, and only music is converted.</summary>
    public bool KeepVideo { get; set; }

    /// <summary>Gets or sets the video codec.</summary>
    public ConversionVideoCodec VideoCodec { get; set; }

    /// <summary>Gets or sets the container of a video.</summary>
    public ConversionContainer Container { get; set; }

    /// <summary>Gets or sets what happens to HDR.</summary>
    public ConversionHdr Hdr { get; set; }

    /// <summary>Gets or sets the audio codec of a video.</summary>
    public ConversionAudioCodec AudioCodec { get; set; }

    /// <summary>Gets or sets the most megabits a second a video may use, or 0 for no limit.</summary>
    public int MaxBitrateMbps { get; set; }

    /// <summary>Gets or sets the most lines a picture may have, such as 1080, or 0 for no limit.</summary>
    public int MaxHeight { get; set; }

    /// <summary>Gets or sets the most audio channels a video's sound may have, or 0 for no limit.</summary>
    public int MaxChannels { get; set; }

    /// <summary>Gets or sets the format of music.</summary>
    public ConversionMusicFormat MusicFormat { get; set; }

    /// <summary>Gets or sets the kilobits a second of converted music.</summary>
    public int MusicBitrateKbps { get; set; }

    /// <summary>Copies the wish with every number inside its limits, since another server sent it.</summary>
    /// <returns>The safe copy, or null when a choice is not one this version knows.</returns>
    public ConversionWish? Checked()
        => System.Enum.IsDefined(VideoCodec) && System.Enum.IsDefined(Container) && System.Enum.IsDefined(Hdr)
            && System.Enum.IsDefined(AudioCodec) && System.Enum.IsDefined(MusicFormat)
                ? new ConversionWish
                {
                    KeepVideo = KeepVideo,
                    VideoCodec = VideoCodec,
                    Container = Container,
                    Hdr = Hdr,
                    AudioCodec = AudioCodec,
                    MaxBitrateMbps = System.Math.Clamp(MaxBitrateMbps, 0, 1000),
                    MaxHeight = MaxHeight <= 0 ? 0 : System.Math.Clamp(MaxHeight, 240, 4320),
                    MaxChannels = MaxChannels <= 0 ? 0 : System.Math.Clamp(MaxChannels, 1, 8),
                    MusicFormat = MusicFormat,
                    MusicBitrateKbps = MusicBitrateKbps <= 0 ? 256 : System.Math.Clamp(MusicBitrateKbps, 64, 512)
                }
                : null;

    /// <summary>Gets a text that is the same for two wishes that give the same file.</summary>
    /// <returns>The text.</returns>
    public string Key()
        => string.Join('|', KeepVideo, (int)VideoCodec, (int)Container, (int)Hdr, (int)AudioCodec, MaxBitrateMbps, MaxHeight, MaxChannels, (int)MusicFormat, MusicBitrateKbps);
}
