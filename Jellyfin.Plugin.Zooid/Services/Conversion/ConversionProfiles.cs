using System;
using System.Collections.Generic;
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

    /// <summary>Gets the format to ask for.</summary>
    /// <param name="config">The configuration to read.</param>
    /// <returns>The format, or null when files are taken as they are.</returns>
    public static ConversionWish? WishOf(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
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
