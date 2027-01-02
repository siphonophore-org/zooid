using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>Video profiles of three kinds of players, for tests that need one.</summary>
internal static class TestProfiles
{
    /// <summary>Gets what a player that reads only AVC and AAC in MP4 asks for.</summary>
    public static ConversionWish Compatible => Of(new PluginConfiguration().AsCompatible());

    /// <summary>Gets what a player that reads HEVC and AVC, and Dolby sound or AAC, asks for.</summary>
    public static ConversionWish Modern => Of(new PluginConfiguration().AsModern());

    /// <summary>Gets what a player that reads AV1, HEVC, and AVC in every kind of HDR asks for.</summary>
    public static ConversionWish Advanced => Of(new PluginConfiguration().AsAdvanced());

    /// <summary>Sets AVC and AAC in MP4, in SDR.</summary>
    public static PluginConfiguration AsCompatible(this PluginConfiguration config)
        => config.Set([ConversionVideoCodec.Avc], [ConversionAudioCodec.Aac, ConversionAudioCodec.Mp3], [ConversionHdr.Sdr]);

    /// <summary>Sets HEVC or AVC with AC3, EAC3, or AAC in MP4, in HDR10 or HLG.</summary>
    public static PluginConfiguration AsModern(this PluginConfiguration config)
        => config.Set([ConversionVideoCodec.Hevc, ConversionVideoCodec.Avc], [ConversionAudioCodec.Ac3, ConversionAudioCodec.Aac, ConversionAudioCodec.Mp3, ConversionAudioCodec.Eac3], [ConversionHdr.Hdr10, ConversionHdr.Hlg]);

    /// <summary>Sets AV1, HEVC, or AVC with any common sound in MP4, in every kind of HDR.</summary>
    public static PluginConfiguration AsAdvanced(this PluginConfiguration config)
        => config.Set(
            [ConversionVideoCodec.Av1, ConversionVideoCodec.Hevc, ConversionVideoCodec.Avc],
            [ConversionAudioCodec.Eac3, ConversionAudioCodec.Ac3, ConversionAudioCodec.Aac, ConversionAudioCodec.Mp3, ConversionAudioCodec.Opus, ConversionAudioCodec.Flac],
            []);

    /// <summary>Empties the video profile, so every video is taken as it is.</summary>
    public static PluginConfiguration TakesEverything(this PluginConfiguration config)
    {
        config.Set([ConversionVideoCodec.Hevc], [ConversionAudioCodec.Aac], []);
        config.ConversionContainers = [];
        config.ConversionVideoCodecs = [];
        config.ConversionAudioCodecs = [];
        return config;
    }

    private static PluginConfiguration Set(this PluginConfiguration config, List<ConversionVideoCodec> video, List<ConversionAudioCodec> audio, List<ConversionHdr> hdr)
    {
        config.ConversionContainers = [ConversionContainer.Mp4];
        config.ConversionContainer = ConversionContainer.Mp4;
        (config.ConversionVideoCodecs, config.ConversionVideoCodec) = (video, video[0]);
        (config.ConversionAudioCodecs, config.ConversionAudioCodec) = (audio, audio[0]);
        config.ConversionHdr = hdr;
        return config;
    }

    private static ConversionWish Of(PluginConfiguration config) => ConversionProfiles.WishOf(config)!;
}
