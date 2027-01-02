using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>
/// What a server's players take, and what a source converts the rest to. An empty list takes everything of its kind.
/// A part of a file that is in its list is never encoded again, unless the file is over a limit.
/// </summary>
public sealed class ConversionWish
{
    /// <summary>Gets or sets the containers taken as they are.</summary>
    public IReadOnlyList<ConversionContainer> Containers { get; set; } = [];

    /// <summary>Gets or sets the container any other becomes.</summary>
    public ConversionContainer Container { get; set; }

    /// <summary>Gets or sets the video codecs taken as they are.</summary>
    public IReadOnlyList<ConversionVideoCodec> VideoCodecs { get; set; } = [];

    /// <summary>Gets or sets the video codec any other becomes.</summary>
    public ConversionVideoCodec VideoCodec { get; set; }

    /// <summary>Gets or sets the kinds of HDR taken as they are. Any other becomes SDR.</summary>
    public IReadOnlyList<ConversionHdr> Hdr { get; set; } = [];

    /// <summary>Gets or sets the audio codecs taken as they are in a video.</summary>
    public IReadOnlyList<ConversionAudioCodec> AudioCodecs { get; set; } = [];

    /// <summary>Gets or sets the audio codec any other becomes in a video.</summary>
    public ConversionAudioCodec AudioCodec { get; set; }

    /// <summary>Gets or sets the most megabits a second a video may use, or 0 for no limit.</summary>
    public int MaxBitrateMbps { get; set; }

    /// <summary>Gets or sets the most lines a picture may have, such as 1080, or 0 for no limit.</summary>
    public int MaxHeight { get; set; }

    /// <summary>Gets or sets the most audio channels a video's sound may have, or 0 for no limit.</summary>
    public int MaxChannels { get; set; }

    /// <summary>Gets or sets the music formats taken as they are.</summary>
    public IReadOnlyList<ConversionMusicFormat> MusicFormats { get; set; } = [];

    /// <summary>Gets or sets the format any other music becomes.</summary>
    public ConversionMusicFormat MusicFormat { get; set; }

    /// <summary>Gets or sets the most kilobits a second lossy music may use, or 0 for no limit.</summary>
    public int MusicBitrateKbps { get; set; }

    /// <summary>Says whether any video could need converting.</summary>
    /// <returns><c>true</c> when a list or a limit is set.</returns>
    public bool WantsVideo() => Containers.Count + VideoCodecs.Count + Hdr.Count + AudioCodecs.Count > 0 || MaxBitrateMbps > 0 || MaxHeight > 0 || MaxChannels > 0;

    /// <summary>Says whether any music could need converting.</summary>
    /// <returns><c>true</c> when a format or a limit is set.</returns>
    public bool WantsMusic() => MusicFormats.Count > 0 || MusicBitrateKbps > 0;

    /// <summary>
    /// Copies the wish with every number inside its limits, since another server sent it.
    /// What a file is converted to is always taken too, so no file is converted twice.
    /// </summary>
    /// <returns>The safe copy, or null when a choice is not one this version knows or can make.</returns>
    public ConversionWish? Checked()
        => Container is ConversionContainer.Mp4 or ConversionContainer.Mkv
            && VideoCodec is ConversionVideoCodec.Avc or ConversionVideoCodec.Hevc or ConversionVideoCodec.Av1
            && AudioCodec is >= ConversionAudioCodec.Aac and <= ConversionAudioCodec.Flac
            && MusicFormat is >= ConversionMusicFormat.Aac and <= ConversionMusicFormat.Flac
            && Known(Containers) && Known(VideoCodecs) && Known(Hdr) && Known(AudioCodecs) && Known(MusicFormats)
                ? new ConversionWish
                {
                    Containers = With(Containers, Container),
                    Container = Container,
                    VideoCodecs = With(VideoCodecs, VideoCodec),
                    VideoCodec = VideoCodec,
                    Hdr = With(Hdr, ConversionHdr.Sdr),
                    AudioCodecs = With(AudioCodecs, AudioCodec),
                    AudioCodec = AudioCodec,
                    MaxBitrateMbps = Math.Clamp(MaxBitrateMbps, 0, 1000),
                    MaxHeight = MaxHeight <= 0 ? 0 : Math.Clamp(MaxHeight, 240, 4320),
                    MaxChannels = MaxChannels <= 0 ? 0 : Math.Clamp(MaxChannels, 1, 8),
                    MusicFormats = With(MusicFormats, MusicFormat),
                    MusicFormat = MusicFormat,
                    MusicBitrateKbps = MusicBitrateKbps <= 0 ? 0 : Math.Clamp(MusicBitrateKbps, 64, 512)
                }
                : null;

    /// <summary>Gets a text that is the same for two wishes that give the same file.</summary>
    /// <returns>The text.</returns>
    public string Key()
        => string.Join('|', Container, VideoCodec, AudioCodec, MusicFormat, MaxBitrateMbps, MaxHeight, MaxChannels, MusicBitrateKbps, string.Join('+', Containers), string.Join('+', VideoCodecs), string.Join('+', Hdr), string.Join('+', AudioCodecs), string.Join('+', MusicFormats));

    private static bool Known<T>(IReadOnlyList<T>? choices)
        where T : struct, Enum => choices?.All(Enum.IsDefined) != false;

    /// <summary>Lists what is taken with what is made first, and the rest once each in one order, so equal choices are equal. An empty list stays empty.</summary>
    private static List<T> With<T>(IReadOnlyList<T>? choices, T made)
        where T : struct, Enum
        => choices is { Count: > 0 } ? choices.Where(c => !EqualityComparer<T>.Default.Equals(c, made)).Distinct().Order().Prepend(made).ToList() : [];
}
