using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Turns the video and audio profiles into the format this server asks its sources for.</summary>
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
        return config.ConversionUse == ConversionUse.Streams ? null : FormatOf(config) is { } wish && (wish.WantsVideo() || wish.WantsMusic()) ? wish : null;
    }

    /// <summary>Gets the format to ask for a stream in.</summary>
    /// <param name="config">The configuration to read.</param>
    /// <returns>The format, or null when videos are streamed as they are.</returns>
    public static ConversionWish? StreamWishOf(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.ConversionUse == ConversionUse.Downloads ? null : FormatOf(config) is { } wish && wish.WantsVideo() ? wish : null;
    }

    /// <summary>
    /// Writes the settings a file is converted with, so two servers can tell that their copies were made the same way.
    /// </summary>
    /// <param name="wish">The format.</param>
    /// <param name="song">Whether the file is music.</param>
    /// <returns>The text, or null when such a file is not converted.</returns>
    public static string? FormatText(ConversionWish? wish, bool song)
    {
        if (wish?.Checked() is not { } format || !(song ? format.WantsMusic() : format.WantsVideo()))
        {
            return null;
        }

        return string.Join(", ", song ? MusicParts(format) : VideoParts(format));
    }

    /// <summary>Lists what a video's format says. A limit that is not set is left out.</summary>
    private static IEnumerable<string> VideoParts(ConversionWish format)
    {
        yield return Taken(format.VideoCodecs, format.VideoCodec);
        yield return Taken(format.AudioCodecs, format.AudioCodec);
        yield return Taken(format.Containers, format.Container);
        yield return format.Hdr.Count == 0 ? "ANY HDR" : string.Join('/', format.Hdr.Select(Upper));
        foreach (var (limit, unit) in new[] { (format.MaxHeight, "p"), (format.MaxBitrateMbps, " Mbps"), (format.MaxChannels, " ch") })
        {
            if (limit > 0)
            {
                yield return limit.ToString(CultureInfo.InvariantCulture) + unit;
            }
        }
    }

    private static IEnumerable<string> MusicParts(ConversionWish format)
    {
        yield return Taken(format.MusicFormats, format.MusicFormat);
        if (format.MusicBitrateKbps > 0)
        {
            yield return format.MusicBitrateKbps.ToString(CultureInfo.InvariantCulture) + " kbps";
        }
    }

    /// <summary>Lists what is taken, with what the rest becomes first.</summary>
    private static string Taken<T>(IReadOnlyList<T> taken, T made)
        where T : struct, Enum => taken.Count == 0 ? Upper(made) + "/ANY" : string.Join('/', taken.Select(Upper));

    private static string Upper<T>(T value)
        where T : struct, Enum => value.ToString().ToUpperInvariant();

    private static ConversionWish? FormatOf(PluginConfiguration config) => new ConversionWish
    {
        Containers = config.ConversionContainers,
        Container = config.ConversionContainer,
        VideoCodecs = config.ConversionVideoCodecs,
        VideoCodec = config.ConversionVideoCodec,
        Hdr = config.ConversionHdr,
        AudioCodecs = config.ConversionAudioCodecs,
        AudioCodec = config.ConversionAudioCodec,
        MaxBitrateMbps = config.ConversionMaxBitrateMbps,
        MaxHeight = config.ConversionMaxHeight,
        MaxChannels = config.ConversionMaxChannels,
        MusicFormats = config.ConversionMusicFormats,
        MusicFormat = config.ConversionMusicFormat,
        MusicBitrateKbps = config.ConversionMusicBitrateKbps
    }.Checked();
}
