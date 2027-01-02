using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>What a video is turned into while it is streamed, and when the original is streamed.</summary>
public sealed partial class ConversionPlannerTests
{
    private static StreamPlan? Stream(ConversionWish wish, params MediaStream[] streams)
        => ConversionPlanner.PlanStream(new ConversionSource(Guid.NewGuid(), "/media/Film.mkv", false, streams, 9_000_000_000, TimeSpan.FromHours(2)), wish);

    /// <summary>
    /// Only the container, the sound, or Dolby Vision over an HDR10 base does not fit.
    /// True: the original is streamed, since the server that plays it handles those itself.
    /// False: a source would encode a picture that was fine.
    /// </summary>
    [Fact]
    public void PlanStream_PictureFits_StreamsTheOriginal()
    {
        Assert.Null(Stream(Compatible, Video("h264"), Sound("truehd", 8)));
        Assert.Null(Stream(Modern, Video("h264"), Sound("aac")));
        Assert.Null(Stream(Modern, Video("hevc", bits: 10, transfer: "smpte2084", dvProfile: 8, compatibility: 1), Sound("dts")));
        Assert.Null(Stream(new ConversionWish { MusicBitrateKbps = 128 }, Video("vc1")));
        Assert.Null(Stream(Compatible, Sound("aac")));
    }

    /// <summary>
    /// A 4K HDR10 film is streamed in each profile, capped at 1080p.
    /// True: the encoder is a fast one, keyframes close their group, and the answer describes what comes out.
    /// False: playback would stall, start on a broken picture, or Jellyfin would encode it a second time.
    /// </summary>
    /// <param name="codec">The codec asked for.</param>
    /// <param name="encoder">The encoder and speed expected.</param>
    /// <param name="made">The codec described.</param>
    /// <param name="range">The range described.</param>
    [Theory]
    [InlineData(ConversionVideoCodec.Avc, "libx264 -preset veryfast", "h264", "SDR")]
    [InlineData(ConversionVideoCodec.Hevc, "libx265 -preset superfast", "hevc", "HDR10")]
    [InlineData(ConversionVideoCodec.Av1, "libsvtav1 -preset 11", "av1", "HDR10")]
    public void PlanStream_DescribesWhatItMakes(ConversionVideoCodec codec, string encoder, string made, string range)
    {
        var wish = new ConversionWish { VideoCodec = codec, AudioCodec = ConversionAudioCodec.Aac, MaxHeight = 1080 };

        var plan = Stream(wish, Video("hevc", 2160, "smpte2084", bits: 10), Sound("truehd", 8), Sound("aac", 2, 2))!;

        var picture = string.Join(' ', plan.Tracks[0]);
        Assert.Contains(encoder, picture, StringComparison.Ordinal);
        Assert.Equal(codec == ConversionVideoCodec.Hevc, picture.Contains("open-gop=0", StringComparison.Ordinal));
        Assert.DoesNotContain("-dolbyvision 1", picture, StringComparison.Ordinal);
        Assert.Equal((made, 1920, 1080, range), (plan.Streams[0].Codec, plan.Streams[0].Width, plan.Streams[0].Height, plan.Streams[0].VideoRangeType.ToString()));
        Assert.Equal(new[] { ("aac", 1), ("aac", 2) }, plan.Streams.Skip(1).Select(s => (s.Codec!, s.Index)));
        Assert.Contains("-c:a:0 copy", string.Join(' ', plan.Tracks[2]), StringComparison.Ordinal);
    }

    /// <summary>
    /// Dolby Vision with no other base is streamed in a smaller size.
    /// True: it is tone mapped to SDR.
    /// False: the picture would be green and purple.
    /// </summary>
    [Fact]
    public void PlanStream_DolbyVisionAlone_IsToneMapped()
        => Assert.Equal("SDR", Stream(new ConversionWish { VideoCodec = ConversionVideoCodec.Hevc, MaxHeight = 1080 }, Video("hevc", 2160, "smpte2084", 5, 0, 10))!.Streams[0].VideoRangeType.ToString());

    /// <summary>
    /// A film whose size says nothing about its picture is streamed, with no bitrate limit.
    /// True: the picture is still described with a bitrate.
    /// False: Jellyfin would not pass it on as it is, and would encode it a second time.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(9_000_000_000)]
    public void PlanStream_AlwaysNamesABitrate(long size)
    {
        var video = Video("hevc");
        video.BitRate = null;

        var plan = ConversionPlanner.PlanStream(new ConversionSource(Guid.NewGuid(), "/media/Film.mkv", false, [video, Sound("aac")], size, TimeSpan.FromHours(2)), Compatible)!;

        Assert.True(plan.Streams[0].BitRate >= 300_000);
    }
}
