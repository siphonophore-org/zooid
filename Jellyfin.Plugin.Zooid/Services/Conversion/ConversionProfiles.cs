using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Turns the chosen profile into the format this server asks its sources for.</summary>
public static class ConversionProfiles
{
    /// <summary>Gets the containers a converted video can have.</summary>
    public static IReadOnlyList<string> VideoExtensions { get; } = new[] { ".mp4", ".mkv" };

    /// <summary>Gets the containers a converted song or audiobook can have.</summary>
    public static IReadOnlyList<string> MusicExtensions { get; } = new[] { ".m4a", ".m4b", ".mp3", ".opus", ".flac" };

    /// <summary>Gets the format to ask for a download in.</summary>
    /// <param name="config">The configuration to read.</param>
    /// <returns>The format, or null when files are taken as they are.</returns>
    public static ConversionWish? WishOf(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.ConversionUse == ConversionUse.Streams ? null : FormatOf(config);
    }

    /// <summary>Gets the format to ask for a stream in.</summary>
    /// <param name="config">The configuration to read.</param>
    /// <returns>The format, or null when videos are streamed as they are.</returns>
    public static ConversionWish? StreamWishOf(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.ConversionUse == ConversionUse.Downloads || config.ConversionProfile == ConversionProfile.Original ? null : FormatOf(config);
    }

    /// <summary>
    /// Writes the settings a file is converted with, so two servers can tell that their copies were made the same way.
    /// </summary>
    /// <param name="wish">The format.</param>
    /// <param name="song">Whether the file is music.</param>
    /// <returns>The text, or null when such a file is not converted.</returns>
    public static string? FormatText(ConversionWish? wish, bool song)
    {
        if (wish?.Checked() is not { } format || (song ? format.MusicFormat == ConversionMusicFormat.Original : format.KeepVideo))
        {
            return null;
        }

        return song
            ? format.MusicFormat == ConversionMusicFormat.Flac ? "Flac" : string.Create(CultureInfo.InvariantCulture, $"{format.MusicFormat} {format.MusicBitrateKbps} kbps")
            : string.Create(CultureInfo.InvariantCulture, $"{format.VideoCodec} {format.AudioCodec} {format.Container} {format.Hdr} {format.MaxHeight}p {format.MaxBitrateMbps} Mbps {format.MaxChannels} ch");
    }

    private static ConversionWish? FormatOf(PluginConfiguration config)
    {
        var wish = config.ConversionProfile switch
        {
            ConversionProfile.Compatible => new ConversionWish { VideoCodec = ConversionVideoCodec.Avc, AudioCodec = ConversionAudioCodec.Aac, Hdr = ConversionHdr.ToneMap, MaxChannels = 6 },
            ConversionProfile.Modern => new ConversionWish { VideoCodec = ConversionVideoCodec.Hevc, AudioCodec = ConversionAudioCodec.Ac3, Hdr = ConversionHdr.KeepSimple },
            ConversionProfile.Advanced => new ConversionWish { VideoCodec = ConversionVideoCodec.Av1, AudioCodec = ConversionAudioCodec.Eac3, Hdr = ConversionHdr.KeepAll },
            ConversionProfile.Custom => new ConversionWish
            {
                VideoCodec = config.ConversionVideoCodec,
                Container = config.ConversionContainer,
                Hdr = config.ConversionHdr,
                AudioCodec = config.ConversionAudioCodec,
                MaxChannels = config.ConversionMaxChannels
            },
            _ => new ConversionWish { KeepVideo = true }
        };
        if (wish.KeepVideo && config.ConversionMusicFormat == ConversionMusicFormat.Original)
        {
            return null;
        }

        wish.MaxBitrateMbps = config.ConversionMaxBitrateMbps;
        wish.MaxHeight = config.ConversionMaxHeight;
        wish.MusicFormat = config.ConversionMusicFormat;
        wish.MusicBitrateKbps = config.ConversionMusicBitrateKbps;
        return wish.Checked();
    }
}
