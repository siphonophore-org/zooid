using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using MediaBrowser.Model.Entities;
using static Jellyfin.Plugin.Zooid.Services.Conversion.AudioPlanner;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>
/// Plans the part of a conversion that video hardware does. The hardware reads and encodes the picture, and the
/// filters between the two are the software ones, so a picture looks the same size and color either way.
/// </summary>
public static partial class ConversionPlanner
{
    /// <summary>The name the opened device goes by in a command line.</summary>
    private const string Device = "hw";

    /// <summary>Gets the hardware encoder of a picture, or null when this hardware cannot make it.</summary>
    private static string? HardwareEncoder(MediaStream video, ConversionWish wish, bool toneMap, HardwareVideo? hardware)
    {
        if (hardware is null || (TenBit(video, wish, toneMap) && hardware.Type is HardwareAccelerationType.rkmpp or HardwareAccelerationType.v4l2m2m))
        {
            return null;
        }

        var name = (wish.VideoCodec switch
        {
            ConversionVideoCodec.Hevc => "hevc_",
            ConversionVideoCodec.Av1 => "av1_",
            _ => "h264_"
        }) + hardware.Type;
        return hardware.Encoders.Contains(name) ? name : null;
    }

    /// <summary>Gets the arguments before the input, which open the device and let it read the file.</summary>
    private static List<string> HardwareInput(MediaStream video, HardwareVideo hardware)
    {
        var a = new List<string>();
        switch (hardware.Type)
        {
            case HardwareAccelerationType.vaapi:
                a.Put("-init_hw_device", "vaapi=" + Device + ":" + hardware.Device, "-filter_hw_device", Device);
                break;
            case HardwareAccelerationType.qsv when hardware.IsWindows:
                a.Put("-init_hw_device", "d3d11va=dx:,vendor=0x8086", "-init_hw_device", "qsv=" + Device + "@dx", "-filter_hw_device", Device);
                break;
            case HardwareAccelerationType.qsv:
                a.Put("-init_hw_device", "vaapi=va:" + (hardware.Device.Length > 0 ? hardware.Device : ",vendor_id=0x8086") + ",driver=iHD", "-init_hw_device", "qsv=" + Device + "@va", "-filter_hw_device", Device);
                break;
        }

        if (!Decodes(video, hardware))
        {
            return a;
        }

        switch (hardware.Type)
        {
            case HardwareAccelerationType.videotoolbox:
                a.Put("-hwaccel", "videotoolbox");
                break;
            case HardwareAccelerationType.nvenc:
                a.Put("-hwaccel", "cuda");
                break;
            case HardwareAccelerationType.vaapi:
                a.Put("-hwaccel", "vaapi", "-hwaccel_device", Device);
                break;
            case HardwareAccelerationType.qsv when !hardware.IsWindows:
                a.Put("-hwaccel", "vaapi", "-hwaccel_device", "va");
                break;
            case HardwareAccelerationType.qsv or HardwareAccelerationType.amf when hardware.IsWindows:
                a.Put("-hwaccel", "d3d11va");
                break;
        }

        return a;
    }

    /// <summary>Says whether the hardware reads a picture. Dolby Vision is read in software, which is sure to see its layers.</summary>
    private static bool Decodes(MediaStream video, HardwareVideo hardware)
    {
        var codec = video.Codec ?? string.Empty;
        return hardware.Decodes.Contains(codec, StringComparer.OrdinalIgnoreCase) && !HasDolbyVision(video.VideoRangeType)
            && ((video.BitDepth ?? 8) <= 8 || (Is(codec, "hevc") ? hardware.DecodesTenBitHevc : Is(codec, "vp9") ? hardware.DecodesTenBitVp9 : Is(codec, "av1")));
    }

    /// <summary>Encodes the video on hardware, with the filters and keyframes the software encoder gets.</summary>
    private static List<string> HardwareEncode(MediaStream video, ConversionWish wish, Need need, string encoder, HardwareVideo hardware, bool live)
    {
        var filters = Filters(video, wish, need.ToneMap);
        var tenBit = TenBit(video, wish, need.ToneMap);
        filters.Add("format=" + (tenBit ? "p010le" : "nv12"));
        if (hardware.Type is HardwareAccelerationType.vaapi or HardwareAccelerationType.qsv)
        {
            filters.Add(hardware.Type == HardwareAccelerationType.qsv ? "hwupload=extra_hw_frames=64" : "hwupload");
        }

        var (bits, most) = HardwareBits(video, wish, need);
        var a = new List<string> { "-c:v", encoder, "-vf", string.Join(',', filters), "-b:v", Text(bits) };
        if (hardware.Type != HardwareAccelerationType.v4l2m2m)
        {
            a.Put("-maxrate", Text(most), "-bufsize", Text(most * 2));
            if (wish.VideoCodec == ConversionVideoCodec.Avc)
            {
                a.Put("-profile:v", "high");
            }
        }

        // Each maker names its speed and its way to start a clean group of pictures at a forced keyframe.
        a.AddRange(hardware.Type switch
        {
            HardwareAccelerationType.videotoolbox => tenBit ? ["-prio_speed", live ? "1" : "0", "-profile:v", "main10"] : ["-prio_speed", live ? "1" : "0"],
            HardwareAccelerationType.nvenc => ["-preset", live ? "p3" : "p6", "-rc", "vbr", "-forced-idr", "1"],
            HardwareAccelerationType.qsv => ["-preset", live ? "veryfast" : "slower", "-forced_idr", "1"],
            HardwareAccelerationType.amf => ["-quality", live ? "speed" : "quality", "-rc", "vbr_peak", "-forced_idr", "1"],
            HardwareAccelerationType.vaapi or HardwareAccelerationType.rkmpp => ["-rc_mode", "VBR"],
            _ => Array.Empty<string>()
        });
        a.Put("-g", Text((int)Math.Ceiling(Rate(video) * (live ? ConvertedStreams.SegmentSeconds : KeyframeSeconds))));
        return a;
    }

    /// <summary>
    /// Gets the bits a second hardware aims for, and the most it may use. Hardware has no quality setting every maker
    /// shares, so the aim follows the picture's size and never passes the limit or the source.
    /// </summary>
    private static (long Aim, long Most) HardwareBits(MediaStream video, ConversionWish wish, Need need)
    {
        var (width, height) = SizeOf(video, wish.MaxHeight);
        var perPixel = wish.VideoCodec switch
        {
            ConversionVideoCodec.Hevc => 0.10,
            ConversionVideoCodec.Av1 => 0.08,
            _ => 0.16
        };

        // Frames past 30 a second differ little from the one before.
        var rate = Rate(video);
        var aim = Math.Max(300_000, (long)(width * (double)height * (rate <= 30 ? rate : 15 + (rate / 2)) * perPixel));
        var most = MostBits(video, wish, need.Limit, need.SourceBits);
        return most <= 0 ? (aim, aim * 2) : (Math.Min(aim, most), Math.Min(aim * 2, most));
    }

    private static double Rate(MediaStream video) => Math.Clamp(video.ReferenceFrameRate ?? 24, 1, 120);
}
