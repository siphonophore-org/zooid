using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using MediaBrowser.Model.Entities;
using static Jellyfin.Plugin.Zooid.Services.Conversion.AudioPlanner;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Plans a video that is converted while it is streamed.</summary>
public static partial class ConversionPlanner
{
    /// <summary>
    /// Plans one stream. Only a picture that does not fit is a reason to convert, since the server that plays it
    /// repackages and converts sound itself. Dolby Vision is left out, and its HDR10 or HLG base is kept.
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="wish">The format asked for.</param>
    /// <param name="hardware">The video hardware of this server, or null to encode in software.</param>
    /// <returns>The plan, or null when the original is streamed.</returns>
    public static StreamPlan? PlanStream(ConversionSource source, ConversionWish wish, HardwareVideo? hardware = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(wish);
        var streams = source.Streams.Where(s => !s.IsExternal).ToList();
        if (source.IsAudio || !wish.WantsVideo() || source.RunTime <= TimeSpan.Zero || streams.FirstOrDefault(s => s.Type == MediaStreamType.Video) is not { } video)
        {
            return null;
        }

        var sounds = streams.Where(s => s.Type == MediaStreamType.Audio).Select(s => (Stream: s, Plan: ForTrack(s, wish, true))).ToList();
        var need = NeedOf(source, video, streams, sounds.Sum(t => t.Plan.Bitrate), wish);
        if (!need.Encodes)
        {
            return null;
        }

        var tracks = new List<IReadOnlyList<string>> { Track(Encode(video, wish, need, dolbyVision: false, live: true)) };
        var made = new List<MediaStream> { Picture(video, wish, need) };
        foreach (var (stream, plan) in sounds)
        {
            var sound = new List<string> { "-map", "0:" + Text(stream.Index) };
            AddTrack(sound, 0, plan);
            tracks.Add(sound);
            made.Add(Sound(stream, plan));
        }

        var encoder = HardwareEncoder(video, wish, need.ToneMap, hardware);
        return new StreamPlan(tracks, made)
        {
            Hardware = encoder is null ? null : new HardwareAttempt(HardwareInput(video, hardware!), Track(HardwareEncode(video, wish, need, encoder, hardware!, live: true)))
        };

        List<string> Track(List<string> encode)
        {
            var track = new List<string> { "-map", "0:" + Text(video.Index) };
            track.AddRange(encode);
            if (wish.VideoCodec == ConversionVideoCodec.Hevc)
            {
                track.Put("-tag:v", "hvc1");
            }

            return track;
        }
    }

    /// <summary>Describes the picture a stream ends up with, which decides how the server that plays it hands it on.</summary>
    private static MediaStream Picture(MediaStream video, ConversionWish wish, Need need)
    {
        var (width, height) = SizeOf(video, wish.MaxHeight);
        var tenBit = TenBit(video, wish, need.ToneMap);
        var fast = (video.ReferenceFrameRate ?? 0) > 31;
        var size = Math.Max(width, height * 16 / 9);
        var (codec, profile, level) = wish.VideoCodec switch
        {
            ConversionVideoCodec.Hevc => ("hevc", tenBit ? "Main 10" : "Main", size > 2048 ? (fast ? 153 : 150) : fast ? 123 : 120),
            ConversionVideoCodec.Av1 => ("av1", "Main", size > 2048 ? (fast ? 13 : 12) : fast ? 9 : 8),
            _ => ("h264", "High", size > 2048 ? (fast ? 52 : 51) : fast ? 42 : 41)
        };

        // Jellyfin encodes a picture again when nothing says how many bits it has, so an unknown one is guessed from its size.
        var known = MostBits(video, wish, need.Limit, need.SourceBits);
        var bits = known > 0 ? known : Math.Max(300_000, (long)(width * (double)height * Math.Clamp(video.ReferenceFrameRate ?? 24, 1, 120) / 10));
        return new MediaStream
        {
            Type = MediaStreamType.Video,
            Index = video.Index,
            Codec = codec,
            Profile = profile,
            Level = level,
            Width = width,
            Height = height,
            AspectRatio = video.AspectRatio,
            AverageFrameRate = video.AverageFrameRate,
            RealFrameRate = video.RealFrameRate,
            BitDepth = tenBit ? 10 : 8,
            PixelFormat = tenBit ? "yuv420p10le" : "yuv420p",
            BitRate = (int)Math.Min(bits, int.MaxValue),
            ColorTransfer = need.ToneMap ? "bt709" : video.ColorTransfer,
            ColorPrimaries = need.ToneMap ? "bt709" : video.ColorPrimaries,
            ColorSpace = need.ToneMap ? "bt709" : video.ColorSpace,
            IsAVC = codec == "h264",
            Language = video.Language,
            IsDefault = true
        };
    }

    /// <summary>Describes one audio track of a stream.</summary>
    private static MediaStream Sound(MediaStream stream, (string? Encoder, int Channels, long Bitrate) plan) => new()
    {
        Type = MediaStreamType.Audio,
        Index = stream.Index,
        Codec = plan.Encoder is null ? stream.Codec : plan.Encoder == "libopus" ? "opus" : plan.Encoder,
        Profile = plan.Encoder is null ? stream.Profile : plan.Encoder == "aac" ? "LC" : null,
        Channels = plan.Channels > 0 ? plan.Channels : stream.Channels,
        ChannelLayout = plan.Encoder is null ? stream.ChannelLayout : null,
        SampleRate = plan.Encoder == "libopus" ? 48000 : stream.SampleRate,
        BitRate = plan.Bitrate > 0 ? (int)plan.Bitrate : stream.BitRate,
        Language = stream.Language,
        Title = stream.Title,
        IsDefault = stream.IsDefault,
        IsForced = stream.IsForced
    };

    /// <summary>Works out the size a picture is scaled to.</summary>
    private static (int Width, int Height) SizeOf(MediaStream video, int maxHeight)
    {
        var (width, height) = (video.Width ?? 0, video.Height ?? 0);
        if (width <= 0 || height <= 0)
        {
            return (width, height);
        }

        var share = PictureFits(video, maxHeight) ? 1 : Math.Min(maxHeight / (double)height, WidthFor(maxHeight) / (double)width);
        return ((int)(width * share / 2) * 2, (int)(height * share / 2) * 2);
    }
}
