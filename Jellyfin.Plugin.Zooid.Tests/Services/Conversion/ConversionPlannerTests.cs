using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>
/// What a video is turned into for each format, and when it is left as it is.
/// </summary>
public sealed partial class ConversionPlannerTests
{
    private static readonly ConversionWish Compatible = new() { VideoCodec = ConversionVideoCodec.Avc, AudioCodec = ConversionAudioCodec.Aac, Hdr = ConversionHdr.ToneMap, MaxChannels = 6 };
    private static readonly ConversionWish Modern = new() { VideoCodec = ConversionVideoCodec.Hevc, AudioCodec = ConversionAudioCodec.Ac3, Hdr = ConversionHdr.KeepSimple };
    private static readonly ConversionWish Advanced = new() { VideoCodec = ConversionVideoCodec.Av1, AudioCodec = ConversionAudioCodec.Eac3, Hdr = ConversionHdr.KeepAll };

    private static MediaStream Video(string codec, int height = 1080, string? transfer = null, int? dvProfile = null, int? compatibility = null, int bits = 8) => new()
    {
        Type = MediaStreamType.Video,
        Index = 0,
        Codec = codec,
        Width = height * 16 / 9,
        Height = height,
        BitDepth = bits,
        BitRate = 8_000_000,
        PixelFormat = bits > 8 ? "yuv420p10le" : "yuv420p",
        ColorTransfer = transfer,
        ColorPrimaries = transfer is null ? null : "bt2020",
        ColorSpace = transfer is null ? null : "bt2020nc",
        DvProfile = dvProfile,
        DvBlSignalCompatibilityId = compatibility,
        RpuPresentFlag = dvProfile is null ? null : 1,
        BlPresentFlag = dvProfile is null ? null : 1
    };

    private static MediaStream Sound(string codec, int channels = 2, int index = 1) => new() { Type = MediaStreamType.Audio, Index = index, Codec = codec, Channels = channels, BitRate = 192_000 };

    private static MediaStream Text(string codec, int index = 2) => new() { Type = MediaStreamType.Subtitle, Index = index, Codec = codec };

    private static ConversionPlan? Plan(ConversionWish wish, string extension, params MediaStream[] streams)
        => ConversionPlanner.Plan(new ConversionSource(Guid.NewGuid(), "/media/Film" + extension, false, streams, 9_000_000_000, TimeSpan.FromHours(2)), wish);

    private static string Line(ConversionPlan? plan) => string.Join(' ', Assert.IsType<ConversionPlan>(plan).Arguments);

    /// <summary>
    /// A file already in the wanted format is offered to the planner.
    /// True: it is taken as it is, at full quality.
    /// False: every file would be encoded again for nothing.
    /// </summary>
    [Fact]
    public void Fits_IsNotConverted()
    {
        Assert.Null(Plan(Compatible, ".mp4", Video("h264"), Sound("aac")));
        Assert.Null(Plan(Modern, ".mp4", Video("hevc", bits: 10), Sound("ac3", 6)));
        Assert.Null(Plan(Advanced, ".mp4", Video("av1", bits: 10), Sound("eac3", 6)));
    }

    /// <summary>
    /// Only the container is wrong.
    /// True: the picture and sound are copied into the new container.
    /// False: quality would be lost to change a wrapper.
    /// </summary>
    [Fact]
    public void WrongContainer_CopiesTheStreams()
    {
        var plan = Plan(Compatible, ".mkv", Video("h264"), Sound("aac"), Text("subrip"));

        Assert.Equal(".mp4", plan!.Extension);
        Assert.Contains("-c:v copy", Line(plan), StringComparison.Ordinal);
        Assert.Contains("-c:a:0 copy", Line(plan), StringComparison.Ordinal);
        Assert.Contains("-c:s:0 mov_text", Line(plan), StringComparison.Ordinal);
    }

    /// <summary>
    /// Each profile meets an SDR file in an old codec.
    /// True: each uses its own encoders.
    /// False: a profile would give files its players cannot open.
    /// </summary>
    [Fact]
    public void OldCodec_UsesEachProfilesEncoders()
    {
        var streams = new[] { Video("vc1"), Sound("dts", 6) };

        Assert.Contains("libx264", Line(Plan(Compatible, ".mkv", streams)), StringComparison.Ordinal);
        Assert.Contains("-c:a:0 aac", Line(Plan(Compatible, ".mkv", streams)), StringComparison.Ordinal);
        Assert.Contains("libx265", Line(Plan(Modern, ".mkv", streams)), StringComparison.Ordinal);
        Assert.Contains("-tag:v hvc1", Line(Plan(Modern, ".mkv", streams)), StringComparison.Ordinal);
        Assert.Contains("-c:a:0 ac3", Line(Plan(Modern, ".mkv", streams)), StringComparison.Ordinal);
        Assert.Contains("libsvtav1", Line(Plan(Advanced, ".mkv", streams)), StringComparison.Ordinal);
        Assert.Contains("-c:a:0 eac3", Line(Plan(Advanced, ".mkv", streams)), StringComparison.Ordinal);
    }

    /// <summary>
    /// A file is encoded in each profile, and another one only gets a new container.
    /// True: what is encoded has a keyframe where Jellyfin cuts it, and a copied picture is left alone.
    /// False: a jump in a converted file would land many seconds from where the viewer asked.
    /// </summary>
    [Fact]
    public void EncodedFile_HasAKeyframeAtEveryCut()
    {
        const string Keyframes = "-force_key_frames expr:gte(t,n_forced*6)";

        Assert.All(new[] { Compatible, Modern, Advanced }, wish => Assert.Contains(Keyframes, Line(Plan(wish, ".mkv", Video("vc1"), Sound("aac"))), StringComparison.Ordinal));
        Assert.Contains("open-gop=0", Line(Plan(Modern, ".mkv", Video("vc1"), Sound("aac"))), StringComparison.Ordinal);
        Assert.DoesNotContain("-force_key_frames", Line(Plan(Compatible, ".mkv", Video("h264"), Sound("aac"))), StringComparison.Ordinal);
    }

    /// <summary>
    /// An HDR10 file meets each profile.
    /// True: Compatible turns it into SDR, and Modern and Advanced keep it in ten bits.
    /// False: SDR screens would show washed out colors, or HDR screens would lose the HDR.
    /// </summary>
    [Fact]
    public void Hdr10_IsToneMappedOnlyForCompatible()
    {
        var hdr = Video("vp9", transfer: "smpte2084", bits: 10);

        Assert.Contains("tonemapx", Line(Plan(Compatible, ".mkv", hdr)), StringComparison.Ordinal);
        Assert.Contains("format=yuv420p ", Line(Plan(Compatible, ".mkv", hdr)) + " ", StringComparison.Ordinal);
        foreach (var wish in new[] { Modern, Advanced })
        {
            Assert.DoesNotContain("tonemapx", Line(Plan(wish, ".mkv", hdr)), StringComparison.Ordinal);
            Assert.Contains("yuv420p10le", Line(Plan(wish, ".mkv", hdr)), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A Dolby Vision file with an HDR10 base meets Modern and Advanced.
    /// True: Modern keeps the base without an encode and drops the Dolby Vision, and Advanced keeps the Dolby Vision, with a second try that leaves it out.
    /// False: a player without Dolby Vision would show wrong colors, or an encoder that refuses it would fail the file.
    /// </summary>
    [Fact]
    public void DolbyVisionWithHdr10_ModernStripsItAndAdvancedKeepsIt()
    {
        var vision = Video("hevc", transfer: "smpte2084", dvProfile: 8, compatibility: 1, bits: 10);
        var modern = Plan(Modern, ".mkv", vision, Sound("ac3"));
        var advanced = Plan(Advanced, ".mkv", vision, Sound("ac3"));

        Assert.Contains("-c:v copy -bsf:v dovi_rpu=strip=1", Line(modern), StringComparison.Ordinal);
        Assert.Contains("-dolbyvision 1", Line(advanced), StringComparison.Ordinal);
        Assert.Contains("-dolbyvision 0", string.Join(' ', advanced!.Fallback!), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Dolby Vision file with no other base meets every profile that has to encode it.
    /// True: it becomes SDR.
    /// False: most screens would show it green and purple.
    /// </summary>
    [Fact]
    public void DolbyVisionAlone_IsToneMapped()
    {
        var vision = Video("hevc", transfer: "smpte2084", dvProfile: 5, compatibility: 0, bits: 10);

        Assert.All(new[] { Compatible, Modern, Advanced }, wish => Assert.Contains("tonemapx", Line(Plan(wish, ".mkv", vision)), StringComparison.Ordinal));
    }

    /// <summary>
    /// A limit on the picture or the bitrate is set.
    /// True: a file over it is scaled or held to it, and one under it is left alone.
    /// False: the limit would be ignored, or small files would be encoded again.
    /// </summary>
    [Fact]
    public void Limits_ApplyOnlyToFilesOverThem()
    {
        var small = new ConversionWish { VideoCodec = ConversionVideoCodec.Avc, MaxHeight = 720 };
        var slow = new ConversionWish { VideoCodec = ConversionVideoCodec.Avc, MaxBitrateMbps = 4 };

        Assert.Contains("min(ih,720)", Line(Plan(small, ".mp4", Video("h264"), Sound("aac"))), StringComparison.Ordinal);
        Assert.Null(Plan(small, ".mp4", Video("h264", 720), Sound("aac")));
        Assert.Contains("-maxrate 3808000", Line(Plan(slow, ".mp4", Video("h264"), Sound("aac"))), StringComparison.Ordinal);
        Assert.Null(Plan(new ConversionWish { VideoCodec = ConversionVideoCodec.Avc, MaxBitrateMbps = 20 }, ".mp4", Video("h264"), Sound("aac")));
    }

    /// <summary>
    /// An interlaced file, and one in ten bit AVC, are in the right codec on paper.
    /// True: both are encoded, and the interlaced one is made progressive.
    /// False: many players could not show them.
    /// </summary>
    [Fact]
    public void UnusualAvc_IsEncoded()
    {
        var interlaced = Video("h264");
        interlaced.IsInterlaced = true;

        Assert.Contains("bwdif", Line(Plan(Compatible, ".mp4", interlaced)), StringComparison.Ordinal);
        Assert.Contains("libx264", Line(Plan(Compatible, ".mp4", Video("h264", bits: 10))), StringComparison.Ordinal);
    }

    /// <summary>
    /// A file has every kind of subtitle.
    /// True: MP4 takes the ones made of text, and MKV takes pictures too.
    /// False: ffmpeg would refuse the whole file over one subtitle.
    /// </summary>
    [Fact]
    public void Subtitles_KeepWhatTheContainerHolds()
    {
        var streams = new[] { Video("vc1"), Text("subrip", 2), Text("PGSSUB", 3), Text("ass", 4), Text("unknown", 5) };
        var mkv = new ConversionWish { VideoCodec = ConversionVideoCodec.Hevc, Container = ConversionContainer.Mkv };

        var mp4Line = Line(Plan(Compatible, ".mkv", streams));
        var mkvLine = Line(Plan(mkv, ".mkv", streams));

        Assert.DoesNotContain("0:3", mp4Line, StringComparison.Ordinal);
        Assert.Contains("-map 0:3", mkvLine, StringComparison.Ordinal);
        Assert.DoesNotContain("0:5", mp4Line + mkvLine, StringComparison.Ordinal);
    }

    /// <summary>
    /// A file with no video, or a server that keeps its videos.
    /// True: nothing is planned.
    /// False: a broken file would be sent to ffmpeg, or videos would be converted against the setting.
    /// </summary>
    [Fact]
    public void NoVideoOrKeptVideo_IsNotConverted()
    {
        Assert.Null(Plan(Compatible, ".mkv", Sound("aac")));
        Assert.Null(Plan(new ConversionWish { KeepVideo = true, MusicFormat = ConversionMusicFormat.Aac }, ".mkv", Video("vc1")));
    }

    /// <summary>
    /// A planned file says how much room it needs.
    /// True: a limit lowers the estimate, and it is never more than the source.
    /// False: a full disk would be found halfway through an encode.
    /// </summary>
    [Fact]
    public void EstimatedBytes_FollowTheLimit()
    {
        var limited = Plan(new ConversionWish { VideoCodec = ConversionVideoCodec.Hevc, MaxBitrateMbps = 1 }, ".mkv", Video("h264"));
        var free = Plan(Modern, ".mkv", Video("h264"));

        Assert.Equal(990_000_000, limited!.EstimatedBytes);
        Assert.Equal(9_000_000_000, free!.EstimatedBytes);
    }
}
