using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Sdk.Generated.Models;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// The quality reader must turn a connection's media info into the measures the version rule compares.
/// </summary>
public class MediaQualityReaderTests
{
    private static BaseItemDto Item(params MediaStream[] streams) =>
        new() { MediaSources = new List<MediaSourceInfo> { new() { MediaStreams = new List<MediaStream>(streams) } } };

    /// <summary>
    /// A 4K Dolby Vision film with TrueHD reads as such.
    /// True: Highest quality can tell the best encode.
    /// False: every version would compare equal.
    /// </summary>
    [Fact]
    public void Read_FullStreams()
    {
        var json = "{\"MediaSources\":[{\"MediaStreams\":[" +
            "{\"Type\":\"Video\",\"Height\":2160,\"BitRate\":40000000,\"VideoRangeType\":\"DOVIWithHDR10\"}," +
            "{\"Type\":\"Audio\",\"Channels\":2,\"Codec\":\"aac\"}," +
            "{\"Type\":\"Audio\",\"Channels\":8,\"Codec\":\"truehd\"}]}]}";
        var item = Jellyfin.Plugin.Zooid.Services.Clients.JellyfinJson.Object(System.Text.Encoding.UTF8.GetBytes(json), BaseItemDto.CreateFromDiscriminatorValue)!;

        var quality = MediaQualityReader.Read(item);

        Assert.Equal(new MediaQuality(2160, HdrKind.DolbyVision, 40_000_000, 8, true), quality);
    }

    /// <summary>
    /// DTS counts as lossless only for its MA profile.
    /// True: DTS-HD MA beats plain DTS.
    /// False: a lossy track would rank as lossless.
    /// </summary>
    [Fact]
    public void Read_DtsProfiles()
    {
        Assert.True(MediaQualityReader.Read(Item(new MediaStream { Type = MediaStream_Type.Audio, Channels = 6, Codec = "dts", Profile = "DTS-HD MA" })).LosslessAudio);
        Assert.False(MediaQualityReader.Read(Item(new MediaStream { Type = MediaStream_Type.Audio, Channels = 6, Codec = "dts", Profile = "DTS" })).LosslessAudio);
    }

    /// <summary>
    /// An item with no media info reads as unknown.
    /// True: an item still being probed never wins on a guess.
    /// False: missing info would throw or rank high.
    /// </summary>
    [Fact]
    public void Read_NoStreams_Unknown()
    {
        Assert.Equal(MediaQuality.Unknown, MediaQualityReader.Read(new BaseItemDto()));
    }
}
