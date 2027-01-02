using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>
/// What a video is turned into for each format, and when it is left as it is.
/// </summary>
public sealed partial class ConversionPlannerTests
{
    private static readonly ConversionWish Compatible = TestProfiles.Compatible;
    private static readonly ConversionWish Modern = TestProfiles.Modern;
    private static readonly ConversionWish Advanced = TestProfiles.Advanced;

    private static ConversionWish WithMkv(ConversionWish wish)
    {
        var both = wish.Checked()!;
        both.Containers = [ConversionContainer.Mp4, ConversionContainer.Mkv];
        return both;
    }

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
    /// Each profile meets every codec its players read, in MP4.
    /// True: Modern takes HEVC and AVC with AAC or Dolby sound, and Advanced takes AV1, HEVC, and AVC with any common sound.
    /// False: hours of encoding would go into a file that played already.
    /// </summary>
    [Theory]
    [InlineData("h264", "aac", true, true, true)]
    [InlineData("h264", "mp3", true, true, true)]
    [InlineData("h264", "ac3", false, true, true)]
    [InlineData("hevc", "aac", false, true, true)]
    [InlineData("hevc", "eac3", false, true, true)]
    [InlineData("hevc", "opus", false, false, true)]
    [InlineData("av1", "flac", false, false, true)]
    [InlineData("av1", "aac", false, false, true)]
    [InlineData("hevc", "dts", false, false, false)]
    [InlineData("vp9", "aac", false, false, false)]
    public void Profile_TakesWhatItsPlayersRead(string video, string audio, bool compatible, bool modern, bool advanced)
        => Assert.Equal(
            (compatible, modern, advanced),
            (Plan(Compatible, ".mp4", Video(video), Sound(audio)) is null, Plan(Modern, ".mp4", Video(video), Sound(audio)) is null, Plan(Advanced, ".mp4", Video(video), Sound(audio)) is null));

    /// <summary>
    /// Modern gets a new container for an AVC film and for an HEVC one, and changes only the sound that no player of it reads.
    /// True: each picture is copied under its own tag, and DTS becomes AC3 beside an AAC track that stays.
    /// False: an AVC film would be marked as HEVC and not open, or good sound would be encoded again.
    /// </summary>
    [Fact]
    public void TakenCodec_IsCopiedUnderItsOwnTag()
    {
        var avc = Line(Plan(Modern, ".mkv", Video("h264"), Sound("dts", 6), Sound("aac", 2, 2)));
        var hevc = Line(Plan(Advanced, ".mkv", Video("hevc"), Sound("aac")));

        Assert.Contains("-c:v copy", avc, StringComparison.Ordinal);
        Assert.DoesNotContain("hvc1", avc, StringComparison.Ordinal);
        Assert.Contains("-c:a:0 ac3", avc, StringComparison.Ordinal);
        Assert.Contains("-c:a:1 copy", avc, StringComparison.Ordinal);
        Assert.Contains("-c:v copy -tag:v hvc1", hevc, StringComparison.Ordinal);
    }

    /// <summary>
    /// A custom profile converts to AVC and takes HEVC too, and HDR films reach it in both codecs.
    /// True: HDR in HEVC stays, and HDR that has to be encoded or sits in AVC becomes SDR.
    /// False: an HDR film would be encoded for nothing, or AVC would carry HDR no player shows.
    /// </summary>
    [Fact]
    public void Hdr_StaysInATakenCodec()
    {
        var wish = new ConversionWish { Containers = [ConversionContainer.Mp4], VideoCodecs = [ConversionVideoCodec.Avc, ConversionVideoCodec.Hevc], VideoCodec = ConversionVideoCodec.Avc };

        Assert.Null(Plan(wish, ".mp4", Video("hevc", transfer: "smpte2084", bits: 10)));
        Assert.Contains("tonemapx", Line(Plan(wish, ".mp4", Video("av1", transfer: "smpte2084", bits: 10))), StringComparison.Ordinal);
        Assert.Contains("tonemapx", Line(Plan(wish, ".mp4", Video("h264", transfer: "smpte2084"))), StringComparison.Ordinal);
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
    /// True: Modern keeps the base without an encode and drops the Dolby Vision. Advanced keeps the Dolby Vision, also when it encodes, with a second try that leaves it out.
    /// False: a player without Dolby Vision would show wrong colors, or an encoder that refuses it would fail the file.
    /// </summary>
    [Fact]
    public void DolbyVisionWithHdr10_ModernStripsItAndAdvancedKeepsIt()
    {
        var vision = Video("hevc", transfer: "smpte2084", dvProfile: 8, compatibility: 1, bits: 10);
        var modern = Plan(Modern, ".mkv", vision, Sound("ac3"));
        var advanced = Plan(Advanced, ".mkv", vision, Sound("ac3"));

        Assert.Contains("-c:v copy -bsf:v dovi_rpu=strip=1", Line(modern), StringComparison.Ordinal);
        Assert.Contains("-c:v copy -tag:v hvc1 -strict unofficial", Line(advanced), StringComparison.Ordinal);

        var smaller = Plan(Small(Advanced), ".mkv", vision, Sound("ac3"));
        Assert.Contains("-dolbyvision 1", Line(smaller), StringComparison.Ordinal);
        Assert.Contains("-dolbyvision 0", string.Join(' ', smaller!.Fallback!), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Dolby Vision file with no other base meets every profile, and Advanced in a smaller size.
    /// True: it becomes SDR wherever it is encoded or its Dolby Vision is not taken, and Advanced keeps one that fits.
    /// False: most screens would show it green and purple.
    /// </summary>
    [Fact]
    public void DolbyVisionAlone_IsToneMapped()
    {
        var vision = Video("hevc", transfer: "smpte2084", dvProfile: 5, compatibility: 0, bits: 10);

        Assert.All(new[] { Compatible, Modern, Small(Advanced) }, wish => Assert.Contains("tonemapx", Line(Plan(wish, ".mkv", vision)), StringComparison.Ordinal));
        Assert.Contains("-c:v copy -tag:v dvh1", Line(Plan(Advanced, ".mkv", vision)), StringComparison.Ordinal);
    }

    private static ConversionWish Small(ConversionWish wish)
    {
        var small = wish.Checked()!;
        small.MaxHeight = 720;
        return small;
    }

    /// <summary>
    /// A limit on the picture or the bitrate is set.
    /// True: a file over it is scaled or held to it, and one under it is left alone.
    /// False: the limit would be ignored, or small files would be encoded again.
    /// </summary>
    [Fact]
    public void Limits_ApplyOnlyToFilesOverThem()
    {
        var small = new ConversionWish { VideoCodecs = [ConversionVideoCodec.Avc], MaxHeight = 720 };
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
    /// A file with every kind of subtitle has to be converted, for players of MP4 alone and for players of MP4 and MKV.
    /// True: it becomes an MKV that holds them all when MKV is taken, and otherwise an MP4 with its text subtitles.
    /// False: image subtitles would be lost for nothing, an MKV would reach a player that cannot open it, or ffmpeg would refuse the whole file.
    /// </summary>
    [Theory]
    [InlineData("PGSSUB")]
    [InlineData("DVDSUB")]
    [InlineData("DVBSUB")]
    public void Subtitles_ImagesStayInAnMkv(string image)
    {
        var streams = new[] { Video("vc1"), Text("subrip", 2), Text(image, 3), Text("ass", 4), Text("unknown", 5) };

        var kept = Plan(WithMkv(Compatible), ".avi", streams);
        var strict = Plan(Compatible, ".mkv", streams);

        Assert.Equal((".mkv", ".mp4"), (kept!.Extension, strict!.Extension));
        Assert.Contains("-map 0:3", Line(kept), StringComparison.Ordinal);
        Assert.Contains("-c:s:1 copy", Line(kept), StringComparison.Ordinal);
        Assert.DoesNotContain("faststart", Line(kept), StringComparison.Ordinal);
        Assert.DoesNotContain("-map 0:3", Line(strict), StringComparison.Ordinal);
        Assert.Contains("-c:s:0 mov_text", Line(strict), StringComparison.Ordinal);
        Assert.DoesNotContain("0:5", Line(kept) + Line(strict), StringComparison.Ordinal);
    }

    /// <summary>
    /// MP4 and MKV are both taken, and files need nothing, new sound, or a container of their own.
    /// True: a file that fits stays whole, one that does not stays in its container, and any other container becomes the one chosen.
    /// False: files would be rewritten for nothing, or move between containers at random.
    /// </summary>
    [Fact]
    public void TakenContainers_StayAsTheyAre()
    {
        var both = WithMkv(Compatible);

        Assert.Null(Plan(both, ".mkv", Video("h264"), Sound("aac"), Text("PGSSUB")));
        Assert.Null(Plan(both, ".mp4", Video("h264"), Sound("aac")));
        Assert.Equal(".mkv", Plan(both, ".mkv", Video("h264"), Sound("dts", 6))!.Extension);
        Assert.Equal(".mp4", Plan(both, ".mp4", Video("h264"), Sound("ac3", 6))!.Extension);
        Assert.Equal(".mp4", Plan(both, ".avi", Video("h264"), Sound("aac"))!.Extension);
        Assert.Null(Plan(new ConversionWish { Containers = [ConversionContainer.Mp4, ConversionContainer.Ts] }, ".m2ts", Video("h264"), Sound("dts")));
    }

    /// <summary>
    /// Codecs MP4 cannot hold well are picked, with MP4 alone and with MKV too.
    /// True: they stay in an MKV, and are converted when MP4 is the only container.
    /// False: ffmpeg would refuse the file, or a picked codec would be encoded again.
    /// </summary>
    [Fact]
    public void CodecsMp4CannotHold_StayInAnMkv()
    {
        var wish = new ConversionWish { Containers = [ConversionContainer.Mp4], VideoCodecs = [ConversionVideoCodec.Hevc, ConversionVideoCodec.Vc1], VideoCodec = ConversionVideoCodec.Hevc, AudioCodecs = [ConversionAudioCodec.Aac, ConversionAudioCodec.Dts] };
        var streams = new[] { Video("vc1"), Sound("dts", 6) };

        Assert.Contains("libx265", Line(Plan(wish, ".avi", streams)), StringComparison.Ordinal);
        Assert.Contains("-c:a:0 aac", Line(Plan(wish, ".avi", streams)), StringComparison.Ordinal);
        Assert.Equal(".mkv", Plan(WithMkv(wish), ".avi", streams)!.Extension);
        Assert.Contains("-c:v copy", Line(Plan(WithMkv(wish), ".avi", streams)), StringComparison.Ordinal);
        Assert.Contains("-c:a:0 copy", Line(Plan(WithMkv(wish), ".avi", streams)), StringComparison.Ordinal);
    }

    /// <summary>
    /// Only a height is set, and every list is empty.
    /// True: any file under it stays as it is, and a larger one becomes the codec chosen.
    /// False: an empty list would mean that nothing is allowed, and a whole library would be converted.
    /// </summary>
    [Fact]
    public void EmptyLists_TakeEverything()
    {
        var wish = new ConversionWish { VideoCodec = ConversionVideoCodec.Hevc, MaxHeight = 720 };

        Assert.Null(Plan(wish, ".avi", Video("msmpeg4v3", 480), Sound("wmav2")));
        Assert.Contains("libx265", Line(Plan(wish, ".mkv", Video("vc1"), Sound("dts"))), StringComparison.Ordinal);
    }

    /// <summary>
    /// Dolby Vision alone is picked beside SDR, and films come in HDR10 and in Dolby Vision over HDR10.
    /// True: the Dolby Vision film stays as it is, and the others become SDR, as does one that has to be encoded.
    /// False: a player would get HDR10 it was not picked for.
    /// </summary>
    [Fact]
    public void DolbyVisionWithoutHdr10_KeepsOnlyDolbyVision()
    {
        var wish = new ConversionWish { VideoCodecs = [ConversionVideoCodec.Hevc], VideoCodec = ConversionVideoCodec.Hevc, Hdr = [ConversionHdr.Sdr, ConversionHdr.Dv] };
        var vision = Video("hevc", transfer: "smpte2084", dvProfile: 8, compatibility: 1, bits: 10);

        Assert.Null(Plan(wish, ".mkv", vision));
        Assert.Contains("tonemapx", Line(Plan(wish, ".mkv", Video("hevc", transfer: "smpte2084", bits: 10))), StringComparison.Ordinal);
        Assert.Contains("tonemapx", Line(Plan(Small(wish), ".mkv", vision)), StringComparison.Ordinal);
    }

    /// <summary>
    /// Files are compared by how many parts are outside a profile, one of them unknown.
    /// True: each part counts once, a file that fits counts none, and an unknown file is the furthest.
    /// False: Closest would take a file that needs more work from the player than another.
    /// </summary>
    [Fact]
    public void Misses_CountsEachPart()
    {
        var limited = new PluginConfiguration { ConversionMaxHeight = 1080, ConversionMaxBitrateMbps = 20, ConversionMaxChannels = 6 }.AsCompatible();
        var wish = ConversionProfiles.WishOf(limited)!;
        int Of(string extension, params MediaStream[] streams) => ConversionPlanner.Misses(new ConversionSource(Guid.NewGuid(), "/media/Film" + extension, false, streams, 9_000_000_000, TimeSpan.FromHours(2)), wish);

        Assert.Equal(0, Of(".mp4", Video("h264"), Sound("aac")));
        Assert.Equal(1, Of(".mp4", Video("h264"), Sound("dts")));
        Assert.Equal(2, Of(".mkv", Video("h264"), Sound("dts")));
        Assert.Equal(3, Of(".mkv", Video("hevc"), Sound("dts")));
        Assert.Equal(7, Of(".mkv", Loud(Video("hevc", 2160, "smpte2084", bits: 10)), Sound("dts", 8)));
        Assert.Equal(int.MaxValue, ConversionPlanner.Misses(null, wish));
        Assert.Equal(int.MaxValue, Of(".mkv"));
    }

    /// <summary>
    /// Songs are compared for a profile of small MP3 files.
    /// True: the format and the bitrate count once each.
    /// False: Closest would do nothing for music.
    /// </summary>
    [Theory]
    [InlineData("mp3", 128_000, 0)]
    [InlineData("mp3", 320_000, 1)]
    [InlineData("flac", 900_000, 1)]
    [InlineData("vorbis", 320_000, 2)]
    public void Misses_CountsMusic(string codec, int bitrate, int misses)
    {
        var song = new MediaStream { Type = MediaStreamType.Audio, Codec = codec, BitRate = bitrate };

        Assert.Equal(misses, ConversionPlanner.Misses(
            new ConversionSource(Guid.NewGuid(), "/music/Song", true, [song], 1000, TimeSpan.FromMinutes(3)),
            new ConversionWish { MusicFormats = [ConversionMusicFormat.Mp3], MusicFormat = ConversionMusicFormat.Mp3, MusicBitrateKbps = 128 }));
    }

    private static MediaStream Loud(MediaStream video)
    {
        video.BitRate = 60_000_000;
        return video;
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
        Assert.Null(Plan(new ConversionWish { MusicFormats = [ConversionMusicFormat.Aac] }, ".mkv", Video("vc1")));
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
