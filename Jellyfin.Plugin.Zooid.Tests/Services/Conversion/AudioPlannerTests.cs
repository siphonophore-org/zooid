using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>What happens to sound, in a video and in a music library.</summary>
public sealed class AudioPlannerTests
{
    private static MediaStream Track(string codec, int channels = 2, int? bitrate = null, string? profile = null)
        => new() { Type = MediaStreamType.Audio, Index = 0, Codec = codec, Channels = channels, BitRate = bitrate, Profile = profile };

    private static ConversionPlan? Music(ConversionMusicFormat format, string extension, MediaStream track, int kbps = 256, bool cover = false)
        => AudioPlanner.ForMusic(
            new ConversionSource(Guid.NewGuid(), "/music/Song" + extension, true, cover ? [track, new MediaStream { Type = MediaStreamType.EmbeddedImage, Index = 1, Codec = "mjpeg" }] : [track], 1000, TimeSpan.FromMinutes(3)),
            new ConversionWish { MusicFormat = format, MusicBitrateKbps = kbps });

    /// <summary>
    /// A codec that holds every bit of its master is told from one that does not.
    /// True: lossless sound is known in each of its codecs.
    /// False: a FLAC setting would blow up lossy files, or skip lossless ones.
    /// </summary>
    [Theory]
    [InlineData("flac", null, true)]
    [InlineData("pcm_s24le", null, true)]
    [InlineData("truehd", null, true)]
    [InlineData("dts", "DTS-HD MA", true)]
    [InlineData("dts", "DTS", false)]
    [InlineData("eac3", null, false)]
    public void IsLossless_KnowsTheCodec(string codec, string? profile, bool lossless)
        => Assert.Equal(lossless, AudioPlanner.IsLossless(Track(codec, profile: profile)));

    /// <summary>
    /// A track meets each codec a video can ask for.
    /// True: a track that fits is kept, and any other gets the codec asked for with no more channels than it holds.
    /// False: sound would be encoded twice, or arrive in a codec the player cannot read.
    /// </summary>
    [Theory]
    [InlineData("aac", 2, ConversionAudioCodec.Aac, 0, null, 2)]
    [InlineData("aac", 6, ConversionAudioCodec.Aac, 2, "aac", 2)]
    [InlineData("truehd", 8, ConversionAudioCodec.Ac3, 0, "ac3", 6)]
    [InlineData("ac3", 6, ConversionAudioCodec.Eac3, 0, null, 6)]
    [InlineData("dts", 6, ConversionAudioCodec.Opus, 0, "libopus", 6)]
    [InlineData("truehd", 8, ConversionAudioCodec.Flac, 0, "flac", 8)]
    [InlineData("dts", 6, ConversionAudioCodec.Flac, 0, "aac", 6)]
    [InlineData("eac3", 6, ConversionAudioCodec.Flac, 0, null, 6)]
    public void ForTrack_KeepsOrEncodes(string codec, int held, ConversionAudioCodec wanted, int most, string? encoder, int channels)
    {
        var plan = AudioPlanner.ForTrack(Track(codec, held), new ConversionWish { AudioCodec = wanted, MaxChannels = most });

        Assert.Equal(encoder, plan.Encoder);
        Assert.Equal(channels, plan.Channels);
    }

    /// <summary>
    /// A song is offered for each music format.
    /// True: a lossless song is converted to the one asked for, and an audiobook stays an M4B.
    /// False: an album would arrive in the wrong format, or a book would lose its chapters.
    /// </summary>
    [Theory]
    [InlineData(ConversionMusicFormat.Aac, ".flac", "flac", ".m4a")]
    [InlineData(ConversionMusicFormat.Mp3, ".flac", "flac", ".mp3")]
    [InlineData(ConversionMusicFormat.Opus, ".wav", "pcm_s16le", ".opus")]
    [InlineData(ConversionMusicFormat.Flac, ".m4a", "alac", ".flac")]
    [InlineData(ConversionMusicFormat.Mp3, ".m4b", "alac", ".m4b")]
    public void ForMusic_LosslessSong_IsConverted(ConversionMusicFormat format, string extension, string codec, string made)
        => Assert.Equal(made, Music(format, extension, Track(codec, bitrate: 1_000_000))!.Extension);

    /// <summary>
    /// A song gains nothing from a conversion.
    /// True: it is taken as it is.
    /// False: it would only lose sound, or grow.
    /// </summary>
    [Theory]
    [InlineData(ConversionMusicFormat.Original, "flac", 900_000)]
    [InlineData(ConversionMusicFormat.Flac, "flac", 900_000)]
    [InlineData(ConversionMusicFormat.Flac, "mp3", 320_000)]
    [InlineData(ConversionMusicFormat.Aac, "mp3", 256_000)]
    [InlineData(ConversionMusicFormat.Mp3, "aac", 128_000)]
    [InlineData(ConversionMusicFormat.Opus, "opus", 128_000)]
    public void ForMusic_NothingGained_IsKept(ConversionMusicFormat format, string codec, int bitrate)
        => Assert.Null(Music(format, "." + codec, Track(codec, bitrate: bitrate)));

    /// <summary>
    /// A song over the bitrate asked for is encoded again, and its cover goes along where the format can hold one.
    /// True: the limit holds for lossy files too, and covers survive.
    /// False: the limit would mean nothing, or albums would lose their covers.
    /// </summary>
    [Fact]
    public void ForMusic_OverTheBitrate_IsEncodedWithItsCover()
    {
        var aac = Music(ConversionMusicFormat.Aac, ".mp3", Track("mp3", bitrate: 320_000), 128, cover: true);
        var opus = Music(ConversionMusicFormat.Opus, ".flac", Track("flac", bitrate: 900_000), 128, cover: true);

        Assert.Contains("-b:a 128000", string.Join(' ', aac!.Arguments), StringComparison.Ordinal);
        Assert.Contains("attached_pic", aac.Arguments);
        Assert.DoesNotContain("attached_pic", opus!.Arguments);
    }

    /// <summary>
    /// An Ogg file keeps its tags on the track.
    /// True: they are read from there.
    /// False: the song would arrive with no title or artist.
    /// </summary>
    [Fact]
    public void ForMusic_OggSource_ReadsTheTracksTags()
        => Assert.Contains("-map_metadata 0:s:a:0", string.Join(' ', Music(ConversionMusicFormat.Mp3, ".ogg", Track("vorbis", bitrate: 320_000))!.Arguments), StringComparison.Ordinal);

    /// <summary>
    /// Each encoder is given a channel layout it takes.
    /// True: odd layouts are turned into one the encoder knows.
    /// False: ffmpeg would refuse the file.
    /// </summary>
    [Theory]
    [InlineData("aac", 6, "5.1")]
    [InlineData("libopus", 4, "quad")]
    [InlineData("ac3", 4, "quad|4.0")]
    [InlineData("aac", 0, null)]
    public void LayoutOf_FitsTheEncoder(string encoder, int channels, string? layout)
        => Assert.Equal(layout, AudioPlanner.LayoutOf(encoder, channels));
}
