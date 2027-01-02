using System;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>What video hardware is asked to do, and what stays in software.</summary>
public sealed partial class ConversionPlannerTests
{
    private static HardwareVideo Hardware(HardwareAccelerationType type, bool windows = false, string device = "")
        => new(type, device, windows, ["h264_" + type, "hevc_" + type], ["hevc", "h264"], true, true);

    private static (string Input, string Arguments, string Software) OnHardware(HardwareVideo hardware, ConversionWish wish, params MediaStream[] streams)
    {
        var plan = ConversionPlanner.Plan(new ConversionSource(Guid.NewGuid(), "/media/Film.mkv", false, streams, 9_000_000_000, TimeSpan.FromHours(2)), wish, hardware)!;
        return (string.Join(' ', plan.Hardware!.Input), string.Join(' ', plan.Hardware.Arguments), string.Join(' ', plan.Arguments));
    }

    /// <summary>
    /// A 10 bit HEVC film becomes AVC on each maker's hardware.
    /// True: the device is opened before the input, and the picture goes to that maker's encoder.
    /// False: ffmpeg would refuse the line, and hardware would never be used.
    /// </summary>
    [Theory]
    [InlineData(HardwareAccelerationType.videotoolbox, false, "", "-hwaccel videotoolbox", "format=nv12 ")]
    [InlineData(HardwareAccelerationType.nvenc, false, "", "-hwaccel cuda", "-forced-idr 1")]
    [InlineData(HardwareAccelerationType.vaapi, false, "/dev/dri/renderD128", "-init_hw_device vaapi=hw:/dev/dri/renderD128 -filter_hw_device hw -hwaccel vaapi -hwaccel_device hw", "format=nv12,hwupload ")]
    [InlineData(HardwareAccelerationType.qsv, false, "", "-init_hw_device vaapi=va:,vendor_id=0x8086,driver=iHD -init_hw_device qsv=hw@va -filter_hw_device hw -hwaccel vaapi -hwaccel_device va", "hwupload=extra_hw_frames=64 ")]
    [InlineData(HardwareAccelerationType.qsv, true, "", "-init_hw_device d3d11va=dx:,vendor=0x8086 -init_hw_device qsv=hw@dx -filter_hw_device hw -hwaccel d3d11va", "-forced_idr 1")]
    [InlineData(HardwareAccelerationType.amf, true, "", "-hwaccel d3d11va", "-rc vbr_peak")]
    [InlineData(HardwareAccelerationType.amf, false, "", "", "-rc vbr_peak")]
    [InlineData(HardwareAccelerationType.rkmpp, false, "", "", "-rc_mode VBR")]
    public void Hardware_OpensTheDeviceAndUsesItsEncoder(HardwareAccelerationType type, bool windows, string device, string input, string part)
    {
        var made = OnHardware(Hardware(type, windows, device), Compatible, Video("hevc", bits: 10), Sound("aac"));

        Assert.Equal(input, made.Input);
        Assert.Contains("-c:v h264_" + type + " ", made.Arguments, StringComparison.Ordinal);
        Assert.Contains(part, made.Arguments + " ", StringComparison.Ordinal);
        Assert.Contains("-force_key_frames expr:gte(t,n_forced*6)", made.Arguments, StringComparison.Ordinal);
        Assert.Contains("libx264", made.Software, StringComparison.Ordinal);
    }

    /// <summary>
    /// An HDR10 film becomes AVC, and then a smaller HEVC one.
    /// True: the first is tone mapped as in software, and the second keeps its 10 bits.
    /// False: HDR would turn gray, or lose the bits it needs.
    /// </summary>
    [Fact]
    public void Hardware_TreatsHdrAsSoftwareDoes()
    {
        var hdr = Video("hevc", height: 2160, transfer: "smpte2084", bits: 10);
        var modern = Modern.Checked()!;
        modern.MaxHeight = 1080;

        Assert.Contains("tonemapx", OnHardware(Hardware(HardwareAccelerationType.videotoolbox), Compatible, hdr).Arguments, StringComparison.Ordinal);
        var smaller = OnHardware(Hardware(HardwareAccelerationType.videotoolbox), modern, hdr).Arguments;
        Assert.DoesNotContain("tonemapx", smaller, StringComparison.Ordinal);
        Assert.Contains("format=p010le", smaller, StringComparison.Ordinal);
        Assert.Contains("-profile:v main10", smaller, StringComparison.Ordinal);
    }

    /// <summary>
    /// Dolby Vision is kept, the codec has no encoder there, or the hardware makes no 10 bit picture.
    /// True: only the software conversion is planned.
    /// False: Dolby Vision would be lost, or each file would fail once before it is converted.
    /// </summary>
    [Fact]
    public void Hardware_LeavesWhatItCannotMake()
    {
        var advanced = Advanced.Checked()!;
        advanced.MaxHeight = 1080;
        var vision = Video("hevc", height: 2160, transfer: "smpte2084", dvProfile: 8, compatibility: 1, bits: 10);
        var modern = Modern.Checked()!;
        modern.MaxHeight = 1080;

        Assert.Null(PlanOn(Hardware(HardwareAccelerationType.nvenc), advanced, vision).Hardware);
        Assert.Null(PlanOn(Hardware(HardwareAccelerationType.nvenc), advanced, Video("vc1")).Hardware);
        Assert.Null(PlanOn(Hardware(HardwareAccelerationType.rkmpp), modern, Video("hevc", height: 2160, transfer: "smpte2084", bits: 10)).Hardware);
    }

    /// <summary>
    /// The codec is not one the hardware reads, or the picture carries Dolby Vision.
    /// True: the file is read in software and still encoded on hardware.
    /// False: a file the hardware cannot read would not be converted on it at all.
    /// </summary>
    [Fact]
    public void Hardware_ReadsOnlyWhatItCan()
    {
        Assert.Empty(OnHardware(Hardware(HardwareAccelerationType.videotoolbox), Compatible, Video("vc1")).Input);
        Assert.Empty(OnHardware(Hardware(HardwareAccelerationType.videotoolbox), Compatible, Video("hevc", transfer: "smpte2084", dvProfile: 8, compatibility: 1, bits: 10)).Input);
        Assert.Empty(OnHardware(Hardware(HardwareAccelerationType.videotoolbox) with { DecodesTenBitHevc = false }, Compatible, Video("hevc", bits: 10)).Input);
    }

    /// <summary>
    /// A 2 Mbps limit is set, and a small source has few bits of its own.
    /// True: hardware aims no higher than either.
    /// False: a converted file would be larger than its original, or over the limit.
    /// </summary>
    [Fact]
    public void Hardware_AimsNoHigherThanTheLimitOrTheSource()
    {
        var limited = Compatible.Checked()!;
        limited.MaxBitrateMbps = 2;
        var small = Video("vc1");
        small.BitRate = 1_500_000;

        Assert.Contains("-b:v 2000000 -maxrate 2000000", OnHardware(Hardware(HardwareAccelerationType.videotoolbox), limited, Video("vc1")).Arguments, StringComparison.Ordinal);
        Assert.Contains("-b:v 1500000 -maxrate 1500000", OnHardware(Hardware(HardwareAccelerationType.videotoolbox), Compatible, small).Arguments, StringComparison.Ordinal);
    }

    /// <summary>
    /// A film is streamed in AVC from a server with hardware.
    /// True: the picture has a fast plan for it beside the software one, with a group of pictures for each segment.
    /// False: streams would stay in software, or their segments would not start on a keyframe.
    /// </summary>
    [Fact]
    public void PlanStream_HasAHardwarePicture()
    {
        var plan = ConversionPlanner.PlanStream(new ConversionSource(Guid.NewGuid(), "/media/Film.mkv", false, [Video("hevc"), Sound("aac")], 9_000_000_000, TimeSpan.FromHours(2)), Compatible, Hardware(HardwareAccelerationType.nvenc))!;
        var picture = string.Join(' ', plan.Hardware!.Arguments);

        Assert.StartsWith("-map 0:0 -c:v h264_nvenc", picture, StringComparison.Ordinal);
        Assert.Contains("-preset p3", picture, StringComparison.Ordinal);
        Assert.EndsWith("-g 72", picture, StringComparison.Ordinal);
        Assert.Contains("libx264", plan.Tracks[0]);
    }

    private static ConversionPlan PlanOn(HardwareVideo hardware, ConversionWish wish, MediaStream video)
        => ConversionPlanner.Plan(new ConversionSource(Guid.NewGuid(), "/media/Film.mkv", false, [video], 9_000_000_000, TimeSpan.FromHours(2)), wish, hardware)!;
}
