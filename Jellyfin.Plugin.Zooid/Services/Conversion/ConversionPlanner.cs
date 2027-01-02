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

    private static readonly string[] Mp4Extensions = { ".mp4", ".m4v" };
    private static readonly string[] MkvExtensions = { ".mkv" };

    /// <summary>Plans one file.</summary>
    /// <param name="source">The file.</param>
    /// <param name="wish">The format asked for.</param>
    /// <returns>The plan, or null when the file is taken as it is.</returns>
    public static ConversionPlan? Plan(ConversionSource source, ConversionWish wish)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(wish);
        return source.IsAudio ? ForMusic(source, wish) : wish.KeepVideo ? null : ForVideo(source, wish);
    }

    private static ConversionPlan? ForVideo(ConversionSource source, ConversionWish wish)
    {
        var streams = source.Streams.Where(s => !s.IsExternal).ToList();
        if (streams.FirstOrDefault(s => s.Type == MediaStreamType.Video) is not { } video)
        {
            return null;
        }

        var tracks = streams.Where(s => s.Type == MediaStreamType.Audio).Select(s => (Stream: s, Plan: ForTrack(s, wish))).ToList();
        var mp4 = wish.Container == ConversionContainer.Mp4;
        var rightContainer = Is(System.IO.Path.GetExtension(source.Path), mp4 ? Mp4Extensions : MkvExtensions);
        var audioBits = tracks.Sum(t => t.Plan.Bitrate);
        var range = video.VideoRangeType;
        var need = NeedOf(source, video, streams, audioBits, wish);
        var (encodes, toneMap) = (need.Encodes, need.ToneMap);
        var dropsDolbyVision = HasDolbyVision(range) && (toneMap || wish.VideoCodec == ConversionVideoCodec.Avc || wish.Hdr != ConversionHdr.KeepAll);
        if (!encodes && !dropsDolbyVision && rightContainer && tracks.All(t => t.Plan.Encoder is null))
        {
            return null;
        }

        var first = Build(true);
        var fallback = encodes && KeepsDolbyVision(range, toneMap, dropsDolbyVision) ? Build(false) : null;
        var estimate = wish.MaxBitrateMbps > 0 && source.RunTime > TimeSpan.Zero
            ? Math.Min(source.Size, (long)(wish.MaxBitrateMbps * 125_000d * source.RunTime.TotalSeconds * 1.1))
            : source.Size;
        return new ConversionPlan(mp4 ? ".mp4" : ".mkv", first, fallback, estimate);

        List<string> Build(bool dolbyVision)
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
            a.AddRange(encodes
                ? Encode(video, wish, need, dolbyVision && KeepsDolbyVision(range, toneMap, dropsDolbyVision), live: false)
                : CopyVideo(video, range, dropsDolbyVision));
            if (mp4 && wish.VideoCodec == ConversionVideoCodec.Hevc)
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
    private static Need NeedOf(ConversionSource source, MediaStream video, List<MediaStream> streams, long audioBits, ConversionWish wish)
    {
        var toneMap = ToneMaps(video.VideoRangeType, video, wish);
        var limit = wish.MaxBitrateMbps <= 0 ? 0 : Math.Max(500_000, (wish.MaxBitrateMbps * 1_000_000L) - audioBits);
        var sourceBits = VideoBits(source, video, streams);
        var encodes = toneMap || !CodecFits(video, wish.VideoCodec) || !PictureFits(video, wish.MaxHeight)
            || (limit > 0 && sourceBits > limit * (100 + Slack) / 100);
        return new Need(encodes, toneMap, limit, sourceBits);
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
        var toneMap = need.ToneMap;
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

        var format = TenBit(video, wish, toneMap) ? "yuv420p10le" : "yuv420p";
        if (toneMap)
        {
            var transfer = IsHlg(video) ? "arib-std-b67" : "smpte2084";
            filters.Insert(0, "setparams=color_primaries=bt2020:color_trc=" + transfer + ":colorspace=bt2020nc");
            filters.Add("tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p");
        }

        filters.Add("format=" + format);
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

        // Jellyfin cuts a video it hands on as it is every 6 seconds, and a jump lands right only when a keyframe is there.
        if (!live)
        {
            a.Put("-force_key_frames", "expr:gte(t,n_forced*6)");
        }

        return a;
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
    private static bool ToneMaps(VideoRangeType range, MediaStream video, ConversionWish wish)
    {
        var hdr = range switch
        {
            VideoRangeType.SDR or VideoRangeType.DOVIWithSDR => false,
            VideoRangeType.Unknown or VideoRangeType.DOVIInvalid => IsPq(video) || IsHlg(video),
            _ => true
        };
        if (!hdr)
        {
            return false;
        }

        if (wish.VideoCodec == ConversionVideoCodec.Avc || wish.Hdr == ConversionHdr.ToneMap)
        {
            return true;
        }

        // Dolby Vision profile 5 has no base another screen can show, so it is kept only as it is.
        return range == VideoRangeType.DOVI
            && (wish.Hdr != ConversionHdr.KeepAll || !CodecFits(video, wish.VideoCodec) || !PictureFits(video, wish.MaxHeight) || wish.MaxBitrateMbps > 0);
    }

    private static bool KeepsDolbyVision(VideoRangeType range, bool toneMap, bool drops)
        => HasDolbyVision(range) && !toneMap && !drops && range != VideoRangeType.DOVI;

    private static bool HasDolbyVision(VideoRangeType range) => range is VideoRangeType.DOVI or VideoRangeType.DOVIWithHDR10 or VideoRangeType.DOVIWithHLG
        or VideoRangeType.DOVIWithSDR or VideoRangeType.DOVIWithEL or VideoRangeType.DOVIWithHDR10Plus or VideoRangeType.DOVIWithELHDR10Plus or VideoRangeType.DOVIInvalid;

    private static bool IsPq(MediaStream video) => Is(video.ColorTransfer ?? string.Empty, "smpte2084");

    private static bool IsHlg(MediaStream video) => Is(video.ColorTransfer ?? string.Empty, "arib-std-b67");

    /// <summary>Says whether the video is in the codec asked for, in a form every player of that codec reads.</summary>
    private static bool CodecFits(MediaStream video, ConversionVideoCodec wanted)
    {
        var codec = video.Codec ?? string.Empty;
        var right = wanted switch
        {
            ConversionVideoCodec.Hevc => Is(codec, "hevc", "h265"),
            ConversionVideoCodec.Av1 => Is(codec, "av1"),
            _ => Is(codec, "h264", "avc")
        };
        var pixels = video.PixelFormat ?? string.Empty;
        var chroma = pixels.Length == 0 || pixels.Contains("420", StringComparison.Ordinal);
        return right && chroma && !video.IsInterlaced && (video.BitDepth ?? 8) <= (wanted == ConversionVideoCodec.Avc ? 8 : 10);
    }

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
            : text || Is(codec, "PGSSUB", "DVDSUB", "DVBSUB", "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle") ? "copy" : null;
    }
}
