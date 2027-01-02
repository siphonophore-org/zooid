using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using MediaBrowser.Model.Entities;
using static Jellyfin.Plugin.Zooid.Services.Conversion.AudioPlanner;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Counts how far a file is from what a server asked for.</summary>
public static partial class ConversionPlanner
{
    /// <summary>
    /// Counts the parts of a file that do not fit: container, video codec, HDR, resolution, bitrate, audio codec, and channels for a video, and format and bitrate for music.
    /// The sound is the track that plays when nobody picks one.
    /// </summary>
    /// <param name="source">The file, or null when it could not be read.</param>
    /// <param name="wish">The format asked for.</param>
    /// <returns>The number of parts, 0 for a file that fits, and <see cref="int.MaxValue"/> for one nothing is known of.</returns>
    public static int Misses(ConversionSource? source, ConversionWish wish)
    {
        ArgumentNullException.ThrowIfNull(wish);
        var streams = source?.Streams.Where(s => !s.IsExternal).ToList();
        var sounds = streams?.Where(s => s.Type == MediaStreamType.Audio).ToList();
        var sound = sounds?.Find(s => s.IsDefault) ?? sounds?.FirstOrDefault();
        if (source is { IsAudio: true })
        {
            if (sound is null)
            {
                return int.MaxValue;
            }

            var (format, bitrate) = MusicFits(sound, wish);
            return (format ? 0 : 1) + (bitrate ? 0 : 1);
        }

        if (streams?.Find(s => s.Type == MediaStreamType.Video) is not { } video)
        {
            return int.MaxValue;
        }

        var limit = wish.MaxBitrateMbps * 1_000_000L;
        var bits = VideoBits(source!, video, streams) + sounds!.Sum(s => (long)(s.BitRate ?? 0));
        bool[] fit =
        [
            ContainerFits(source!.Path, wish),
            CodecFits(video, wish),
            !ToneMaps(video.VideoRangeType, video, wish, encodes: false) && (Takes(wish, ConversionHdr.Dv) || !HasDolbyVision(video.VideoRangeType)),
            PictureFits(video, wish.MaxHeight),
            limit <= 0 || bits <= limit * (100 + Slack) / 100,
            sound is null || CodecTaken(sound, wish),
            sound is null || wish.MaxChannels <= 0 || (sound.Channels ?? 0) <= wish.MaxChannels
        ];
        return fit.Count(f => !f);
    }
}
