using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using MediaBrowser.Model.Entities;
using static Jellyfin.Plugin.Zooid.Services.Conversion.AudioPlanner;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>
/// Decides whether a file has to be converted to fit what a server asked for, and how.
/// Everything that already fits is copied as it is, so only the parts that do not fit lose quality.
/// </summary>
public static partial class ConversionPlanner
{
    /// <summary>How far over a limit a file may be and still be taken as it is, in percent.</summary>
    private const int Slack = 5;

    /// <summary>How many seconds lie between two keyframes of a file. Jellyfin cuts a video it hands on as it is at the same times.</summary>
    private const int KeyframeSeconds = 6;

    /// <summary>Plans one file.</summary>
    /// <param name="source">The file.</param>
    /// <param name="wish">The format asked for.</param>
    /// <param name="hardware">The video hardware of this server, or null to encode in software.</param>
    /// <returns>The plan, or null when the file is taken as it is.</returns>
    public static ConversionPlan? Plan(ConversionSource source, ConversionWish wish, HardwareVideo? hardware = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(wish);
        return source.IsAudio ? ForMusic(source, wish) : wish.WantsVideo() ? ForVideo(source, wish, hardware) : null;
    }

    /// <summary>Says whether a file is in a container that is taken.</summary>
    private static bool ContainerFits(string path, ConversionWish wish)
        => wish.Containers.Count == 0 || wish.Containers.Any(c => Is(System.IO.Path.GetExtension(path), c switch
        {
            ConversionContainer.Mp4 => [".mp4", ".m4v"],
            ConversionContainer.Ts => [".ts", ".m2ts", ".mts"],
            _ => ["." + c]
        }));

    /// <summary>
    /// Says whether a file is rewritten as an MP4 and not as an MKV. It stays in the one it has when that is taken.
    /// MP4 cannot hold image subtitles and some codecs, so a file with any becomes an MKV when that is taken too.
    /// </summary>
    private static bool MakesMp4(ConversionSource source, MediaStream video, List<MediaStream> streams, ConversionWish wish)
    {
        var mkvTaken = wish.Containers.Count == 0 || wish.Containers.Contains(ConversionContainer.Mkv);
        var needsMkv = streams.Exists(s => IsImageSubtitle(s) || (s.Type == MediaStreamType.Audio && TrackFits(s, wish) && !Mp4Holds(s)))
            || (CodecFits(video, wish) && !Mp4HoldsPicture(video));
        if (mkvTaken && (needsMkv || Is(System.IO.Path.GetExtension(source.Path), ".mkv")))
        {
            return false;
        }

        return wish.Container == ConversionContainer.Mp4 || (Is(System.IO.Path.GetExtension(source.Path), ".mp4", ".m4v") && ContainerFits(source.Path, wish));
    }

    private static bool Mp4HoldsPicture(MediaStream video) => Is(video.Codec ?? string.Empty, "h264", "avc", "hevc", "h265", "av1", "vp9", "mpeg4", "mpeg2video", "mpeg2");

    private static bool Takes(ConversionWish wish, ConversionHdr range) => wish.Hdr.Count == 0 || wish.Hdr.Contains(range);

    private static ConversionPlan? ForVideo(ConversionSource source, ConversionWish wish, HardwareVideo? hardware)
    {
        var streams = source.Streams.Where(s => !s.IsExternal).ToList();
        if (streams.FirstOrDefault(s => s.Type == MediaStreamType.Video) is not { } video)
        {
            return null;
        }

        var range = video.VideoRangeType;
        var mp4 = MakesMp4(source, video, streams, wish);

        // A file in a container that is taken stays whole when the rest fits. Once it is rewritten, its new container has to hold every part.
        var rightContainer = ContainerFits(source.Path, wish);
        var (tracks, need, dropsDolbyVision) = Parts(mp4 && !rightContainer);
        if (!need.Encodes && !dropsDolbyVision && rightContainer && tracks.TrueForAll(t => t.Plan.Encoder is null))
        {
            return null;
        }

        (tracks, need, dropsDolbyVision) = Parts(mp4);
        var (encodes, toneMap) = (need.Encodes, need.ToneMap);
        var first = Build(true);
        var keepsVision = encodes && KeepsDolbyVision(range, toneMap, dropsDolbyVision);
        var fallback = keepsVision ? Build(false) : null;

        // Only the software encoders write Dolby Vision.
        var encoder = encodes && !keepsVision ? HardwareEncoder(video, wish, toneMap, hardware) : null;
        var estimate = wish.MaxBitrateMbps > 0 && source.RunTime > TimeSpan.Zero
            ? Math.Min(source.Size, (long)(wish.MaxBitrateMbps * 125_000d * source.RunTime.TotalSeconds * 1.1))
            : source.Size;
        return new ConversionPlan(mp4 ? ".mp4" : ".mkv", first, fallback, estimate)
        {
            Hardware = encoder is null ? null : new HardwareAttempt(HardwareInput(video, hardware!), Build(false, encoder))
        };

        (List<(MediaStream Stream, (string? Encoder, int Channels, long Bitrate) Plan)> Tracks, Need Need, bool DropsDolbyVision) Parts(bool intoMp4)
        {
            var sounds = streams.Where(s => s.Type == MediaStreamType.Audio).Select(s => (Stream: s, Plan: ForTrack(s, wish, intoMp4))).ToList();
            var picture = NeedOf(source, video, streams, sounds.Sum(t => t.Plan.Bitrate), wish, intoMp4 && !Mp4HoldsPicture(video));
            return (sounds, picture, HasDolbyVision(range) && (picture.ToneMap || !Takes(wish, ConversionHdr.Dv)));
        }

        List<string> Build(bool dolbyVision, string? hardwareEncoder = null)
        {
            var a = new List<string> { "-map", "0:" + Text(video.Index) };
            foreach (var (stream, _) in tracks)
            {
                a.Put("-map", "0:" + Text(stream.Index));
            }

            var subtitles = streams.Where(s => s.Type == MediaStreamType.Subtitle).Select(s => (Stream: s, Codec: SubtitleCodec(s, mp4))).Where(s => s.Codec is not null).ToList();
            foreach (var (stream, _) in subtitles)
            {
                a.Put("-map", "0:" + Text(stream.Index));
            }

            if (!mp4)
            {
                a.Put("-map", "0:t?", "-c:t", "copy");
            }

            a.Put("-dn", "-map_metadata", "0", "-map_chapters", "0");
            a.AddRange(hardwareEncoder is not null ? HardwareEncode(video, wish, need, hardwareEncoder, hardware!, live: false)
                : encodes ? Encode(video, wish, need, dolbyVision && KeepsDolbyVision(range, toneMap, dropsDolbyVision), live: false)
                : CopyVideo(video, range, dropsDolbyVision));
            if (encodes)
            {
                a.Put("-force_key_frames", "expr:gte(t,n_forced*" + Text(KeyframeSeconds) + ")");
            }

            if (mp4 && (encodes ? wish.VideoCodec == ConversionVideoCodec.Hevc : IsCodec(video, ConversionVideoCodec.Hevc)))
            {
                // Dolby Vision profile 5 has no other base, which its own tag says.
                a.Put("-tag:v", range == VideoRangeType.DOVI && !toneMap ? "dvh1" : "hvc1");
            }

            if (HasDolbyVision(range) && !dropsDolbyVision && !toneMap)
            {
                a.Put("-strict", "unofficial");
            }

            for (var i = 0; i < tracks.Count; i++)
            {
                AddTrack(a, i, tracks[i].Plan);
            }

            for (var i = 0; i < subtitles.Count; i++)
            {
                a.Put("-c:s:" + Text(i), subtitles[i].Codec!);
            }

            if (mp4)
            {
                a.Put("-movflags", "+faststart");
            }

            return a;
        }
    }

    /// <summary>What has to change in a picture, with the bits a second it may have and the ones it has now.</summary>
    private sealed record Need(bool Encodes, bool ToneMap, long Limit, long SourceBits);

    /// <summary>Works out whether the picture has to be encoded again.</summary>
    private static Need NeedOf(ConversionSource source, MediaStream video, List<MediaStream> streams, long audioBits, ConversionWish wish, bool mustEncode = false)
    {
        var limit = wish.MaxBitrateMbps <= 0 ? 0 : Math.Max(500_000, (wish.MaxBitrateMbps * 1_000_000L) - audioBits);
        var sourceBits = VideoBits(source, video, streams);
        var encodes = mustEncode || !CodecFits(video, wish) || !PictureFits(video, wish.MaxHeight)
            || (limit > 0 && sourceBits > limit * (100 + Slack) / 100);
        var toneMap = ToneMaps(video.VideoRangeType, video, wish, encodes);
        return new Need(encodes || toneMap, toneMap, limit, sourceBits);
    }

    /// <summary>Adds the arguments of one audio track.</summary>
    private static void AddTrack(List<string> arguments, int index, (string? Encoder, int Channels, long Bitrate) plan)
    {
        var at = Text(index);
        arguments.Put("-c:a:" + at, plan.Encoder ?? "copy");
        if (plan.Encoder is null)
        {
            return;
        }

        if (LayoutOf(plan.Encoder, plan.Channels) is { } layout)
        {
            arguments.Put("-filter:a:" + at, "aformat=channel_layouts=" + layout);
        }

        if (plan.Bitrate > 0)
        {
            arguments.Put("-b:a:" + at, Text(plan.Bitrate));
        }
    }

    /// <summary>Copies the video, taking Dolby Vision out when it is not wanted.</summary>
    private static List<string> CopyVideo(MediaStream video, VideoRangeType range, bool dropsDolbyVision)
    {
        var a = new List<string> { "-c:v", "copy" };
        if (dropsDolbyVision)
        {
            var strip = "dovi_rpu=strip=1";
            a.Put("-bsf:v", Is(video.Codec ?? string.Empty, "hevc", "h265") && range is VideoRangeType.DOVIWithEL or VideoRangeType.DOVIWithELHDR10Plus ? "filter_units=remove_types=63," + strip : strip);
        }

        return a;
    }

    /// <summary>
    /// Encodes the video, scaled, deinterlaced, and tone mapped as needed. A live one is encoded fast enough to play
    /// while it is made. Every keyframe is a place a player can start from.
    /// </summary>
    private static List<string> Encode(MediaStream video, ConversionWish wish, Need need, bool dolbyVision, bool live)
    {
        var filters = Filters(video, wish, need.ToneMap);
        filters.Add("format=" + (TenBit(video, wish, need.ToneMap) ? "yuv420p10le" : "yuv420p"));
        var (encoder, preset, quality) = wish.VideoCodec switch
        {
            ConversionVideoCodec.Hevc => ("libx265", live ? "superfast" : "medium", 22),
            ConversionVideoCodec.Av1 => ("libsvtav1", live ? "11" : "8", 28),
            _ => ("libx264", live ? "veryfast" : "medium", 20)
        };
        var a = new List<string> { "-c:v", encoder, "-preset", preset, "-crf", Text(quality), "-vf", string.Join(',', filters) };
        var most = MostBits(video, wish, need.Limit, need.SourceBits);
        if (most > 0)
        {
            a.Put("-maxrate", Text(most), "-bufsize", Text(most * 2));
        }

        if (encoder is "libx265" or "libsvtav1")
        {
            a.Put("-dolbyvision", dolbyVision ? "1" : "0");
        }

        if (encoder == "libx265")
        {
            a.Put("-x265-params", "log-level=error:open-gop=0");
        }

        return a;
    }

    /// <summary>Lists what is done to the picture before it is encoded: deinterlacing, scaling, and tone mapping, each only when needed.</summary>
    private static List<string> Filters(MediaStream video, ConversionWish wish, bool toneMap)
    {
        var filters = new List<string>();
        if (video.IsInterlaced)
        {
            filters.Add("bwdif=mode=send_frame:deint=interlaced");
        }

        if (!PictureFits(video, wish.MaxHeight))
        {
            filters.Add("scale=w='min(iw," + Text(WidthFor(wish.MaxHeight)) + ")':h='min(ih," + Text(wish.MaxHeight) + ")':force_original_aspect_ratio=decrease:force_divisible_by=2");
        }
        else if (video.Width % 2 == 1 || video.Height % 2 == 1)
        {
            filters.Add("scale=w='trunc(iw/2)*2':h='trunc(ih/2)*2'");
        }

        if (toneMap)
        {
            var transfer = IsHlg(video) ? "arib-std-b67" : "smpte2084";
            filters.Insert(0, "setparams=color_primaries=bt2020:color_trc=" + transfer + ":colorspace=bt2020nc");
            filters.Add("tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p");
        }

        return filters;
    }

    /// <summary>Gets the most bits a second the picture gets, or 0 when nothing says.</summary>
    private static long MostBits(MediaStream video, ConversionWish wish, long limit, long sourceBits)
    {
        // An older codec needs more room for the same picture, and no codec needs more than a little above its source.
        var efficient = Is(video.Codec ?? string.Empty, "hevc", "h265", "av1", "vp9");
        var ceiling = sourceBits <= 0 ? 0 : wish.VideoCodec == ConversionVideoCodec.Avc && efficient ? sourceBits * 3 / 2 : sourceBits;
        var most = limit > 0 && ceiling > 0 ? Math.Min(limit, ceiling) : Math.Max(limit, ceiling);
        return most > 0 ? Math.Max(most, 300_000) : 0;
    }

    private static bool TenBit(MediaStream video, ConversionWish wish, bool toneMap)
        => !toneMap && wish.VideoCodec != ConversionVideoCodec.Avc && (video.BitDepth > 8 || video.VideoRange == VideoRange.HDR);

    /// <summary>Says whether the picture has to become SDR.</summary>
    private static bool ToneMaps(VideoRangeType range, MediaStream video, ConversionWish wish, bool encodes)
    {
        // Dolby Vision is sure to stay only in a picture that is copied, and profile 5 has no base another screen can show.
        var vision = HasDolbyVision(range) && !encodes && Takes(wish, ConversionHdr.Dv);
        return range switch
        {
            VideoRangeType.SDR or VideoRangeType.DOVIWithSDR => false,
            VideoRangeType.DOVI => !vision,
            _ when IsPq(video) || IsHlg(video) || range is not (VideoRangeType.Unknown or VideoRangeType.DOVIInvalid)
                => (encodes && wish.VideoCodec == ConversionVideoCodec.Avc) || !(vision || Takes(wish, IsHlg(video) || range is VideoRangeType.HLG or VideoRangeType.DOVIWithHLG ? ConversionHdr.Hlg : ConversionHdr.Hdr10)),
            _ => false
        };
    }

    private static bool KeepsDolbyVision(VideoRangeType range, bool toneMap, bool drops)
        => HasDolbyVision(range) && !toneMap && !drops && range != VideoRangeType.DOVI;

    private static bool HasDolbyVision(VideoRangeType range) => range is VideoRangeType.DOVI or VideoRangeType.DOVIWithHDR10 or VideoRangeType.DOVIWithHLG
        or VideoRangeType.DOVIWithSDR or VideoRangeType.DOVIWithEL or VideoRangeType.DOVIWithHDR10Plus or VideoRangeType.DOVIWithELHDR10Plus or VideoRangeType.DOVIInvalid;

    private static bool IsPq(MediaStream video) => Is(video.ColorTransfer ?? string.Empty, "smpte2084");

    private static bool IsHlg(MediaStream video) => Is(video.ColorTransfer ?? string.Empty, "arib-std-b67");

    /// <summary>Says whether the video is in a codec that is taken, in a form every player of that codec reads.</summary>
    private static bool CodecFits(MediaStream video, ConversionWish wish)
    {
        if (wish.VideoCodecs.Count == 0 || (wish.VideoCodecs.Any(c => IsCodec(video, c)) && (IsCodec(video, ConversionVideoCodec.Mpeg2) || IsCodec(video, ConversionVideoCodec.Vc1))))
        {
            return true;
        }

        var avc = IsCodec(video, ConversionVideoCodec.Avc);
        var pixels = video.PixelFormat ?? string.Empty;
        var chroma = pixels.Length == 0 || pixels.Contains("420", StringComparison.Ordinal);
        return wish.VideoCodecs.Any(c => IsCodec(video, c)) && chroma && !video.IsInterlaced
            && (video.BitDepth ?? 8) <= (avc ? 8 : 10) && !(avc && video.VideoRange == VideoRange.HDR);
    }

    private static bool IsCodec(MediaStream video, ConversionVideoCodec codec) => codec switch
    {
        ConversionVideoCodec.Hevc => Is(video.Codec ?? string.Empty, "hevc", "h265"),
        ConversionVideoCodec.Mpeg2 => Is(video.Codec ?? string.Empty, "mpeg2video", "mpeg2"),
        ConversionVideoCodec.Av1 or ConversionVideoCodec.Vp9 or ConversionVideoCodec.Vc1 => Is(video.Codec ?? string.Empty, codec.ToString()),
        _ => Is(video.Codec ?? string.Empty, "h264", "avc")
    };

    /// <summary>Says whether the picture fits in a 16 by 9 box of the height asked for.</summary>
    private static bool PictureFits(MediaStream video, int maxHeight)
        => maxHeight <= 0 || ((video.Height ?? 0) <= maxHeight && (video.Width ?? 0) <= WidthFor(maxHeight));

    private static int WidthFor(int height) => (int)Math.Round(height * 16 / 9d / 2) * 2;

    /// <summary>Gets the video's bits a second, worked out from the file when the stream does not say, or 0.</summary>
    private static long VideoBits(ConversionSource source, MediaStream video, List<MediaStream> streams)
    {
        if (video.BitRate is > 0)
        {
            return video.BitRate.Value;
        }

        if (source.RunTime <= TimeSpan.Zero || source.Size <= 0)
        {
            return 0;
        }

        var all = (long)(source.Size * 8 / source.RunTime.TotalSeconds);
        return Math.Max(0, all - streams.Where(s => s.Type == MediaStreamType.Audio).Sum(s => (long)(s.BitRate ?? 0)));
    }

    private static bool IsImageSubtitle(MediaStream stream)
        => stream.Type == MediaStreamType.Subtitle && Is(stream.Codec ?? string.Empty, "PGSSUB", "DVDSUB", "DVBSUB", "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle");

    /// <summary>Gets the codec a subtitle is written with, or null when the container cannot hold it.</summary>
    private static string? SubtitleCodec(MediaStream stream, bool mp4)
    {
        var codec = stream.Codec ?? string.Empty;
        var text = Is(codec, "subrip", "srt", "ass", "ssa", "webvtt", "vtt", "mov_text", "text");
        if (mp4)
        {
            return text ? "mov_text" : null;
        }

        return Is(codec, "mov_text", "text") ? "srt"
            : text || IsImageSubtitle(stream) ? "copy" : null;
    }
}
