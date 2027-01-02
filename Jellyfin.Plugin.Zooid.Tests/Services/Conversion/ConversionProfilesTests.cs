using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>What the two profiles ask a source for.</summary>
public sealed class ConversionProfilesTests
{
    private static string? Text(PluginConfiguration config, bool song = false) => ConversionProfiles.FormatText(ConversionProfiles.WishOf(config), song);

    /// <summary>
    /// Nothing is picked, then only the audio profile, then only a limit on videos.
    /// True: nothing is asked for until something is picked, and each profile leaves the other's files alone.
    /// False: every file would take a question to the source, or a music format would convert films.
    /// </summary>
    [Fact]
    public void WishOf_AsksOnlyForWhatIsPicked()
    {
        Assert.Null(ConversionProfiles.WishOf(new PluginConfiguration()));
        Assert.Null(ConversionProfiles.StreamWishOf(new PluginConfiguration { ConversionUse = ConversionUse.All }));

        var music = new PluginConfiguration { ConversionUse = ConversionUse.All, ConversionMusicFormats = [ConversionMusicFormat.Mp3], ConversionMusicFormat = ConversionMusicFormat.Mp3 };
        Assert.Equal(("MP3", null), (Text(music, song: true), Text(music)));
        Assert.Null(ConversionProfiles.StreamWishOf(music));

        var small = new PluginConfiguration { ConversionMaxHeight = 1080 };
        Assert.Equal((null, "HEVC/ANY, AAC/ANY, MP4/ANY, ANY HDR, 1080p"), (Text(small, song: true), Text(small)));
    }

    /// <summary>
    /// Convert is set to each of its choices.
    /// True: downloads, streams, or both are asked for in the format.
    /// False: a server would convert what nobody asked it to.
    /// </summary>
    [Theory]
    [InlineData(ConversionUse.Downloads, true, false)]
    [InlineData(ConversionUse.Streams, false, true)]
    [InlineData(ConversionUse.All, true, true)]
    public void Use_DecidesWhatIsConverted(ConversionUse use, bool downloads, bool streams)
    {
        var config = new PluginConfiguration { ConversionUse = use }.AsModern();

        Assert.Equal((downloads, streams), (ConversionProfiles.WishOf(config) is not null, ConversionProfiles.StreamWishOf(config) is not null));
    }

    /// <summary>
    /// Every choice of both profiles is made.
    /// True: each is asked for.
    /// False: a setting would be ignored.
    /// </summary>
    [Fact]
    public void FormatText_NamesEveryChoice()
    {
        var config = new PluginConfiguration
        {
            ConversionContainers = [ConversionContainer.Mp4, ConversionContainer.Mkv],
            ConversionContainer = ConversionContainer.Mkv,
            ConversionVideoCodecs = [ConversionVideoCodec.Vp9, ConversionVideoCodec.Hevc, ConversionVideoCodec.Av1],
            ConversionVideoCodec = ConversionVideoCodec.Av1,
            ConversionHdr = [ConversionHdr.Dv, ConversionHdr.Hdr10],
            ConversionAudioCodecs = [ConversionAudioCodec.Truehd, ConversionAudioCodec.Opus],
            ConversionAudioCodec = ConversionAudioCodec.Opus,
            ConversionMaxChannels = 6,
            ConversionMaxHeight = 1080,
            ConversionMaxBitrateMbps = 8,
            ConversionMusicFormats = [ConversionMusicFormat.Flac, ConversionMusicFormat.Mp3],
            ConversionMusicFormat = ConversionMusicFormat.Mp3,
            ConversionMusicBitrateKbps = 128
        };

        Assert.Equal("AV1/HEVC/VP9, OPUS/TRUEHD, MKV/MP4, SDR/HDR10/DV, 1080p, 8 Mbps, 6 ch", Text(config));
        Assert.Equal("MP3/FLAC, 128 kbps", Text(config, song: true));
    }

    /// <summary>
    /// The longest text every choice together can give is kept with a copy.
    /// True: the record takes it.
    /// False: a copy made with many choices would lose its record, and be converted again elsewhere.
    /// </summary>
    [Fact]
    public void FormatText_Longest_FitsInTheRecord()
    {
        var config = new PluginConfiguration
        {
            ConversionContainers = [.. System.Enum.GetValues<ConversionContainer>()],
            ConversionVideoCodecs = [.. System.Enum.GetValues<ConversionVideoCodec>()],
            ConversionHdr = [.. System.Enum.GetValues<ConversionHdr>()],
            ConversionAudioCodecs = [.. System.Enum.GetValues<ConversionAudioCodec>()],
            ConversionMaxChannels = 8,
            ConversionMaxHeight = 4320,
            ConversionMaxBitrateMbps = 1000
        };

        Assert.True(new ConversionRecord(1, Text(config)!).IsValid);
    }

    /// <summary>
    /// The settings text is written for the same choices in another order, and for one different choice each.
    /// True: it is the same for the same settings and differs for any other.
    /// False: a copy in the wrong format would pass for the right one, or the same film would be converted twice.
    /// </summary>
    [Fact]
    public void FormatText_TellsSettingsApart()
    {
        var modern = Text(new PluginConfiguration().AsModern());
        var reordered = new PluginConfiguration().AsModern();
        reordered.ConversionAudioCodecs.Reverse();

        Assert.Equal(modern, Text(reordered));
        Assert.NotEqual(modern, Text(new PluginConfiguration().AsCompatible()));
        Assert.NotEqual(modern, Text(new PluginConfiguration().AsAdvanced()));
        Assert.NotEqual(modern, Text(new PluginConfiguration { ConversionMaxHeight = 1080 }.AsModern()));
        Assert.NotEqual(modern, Text(new PluginConfiguration { ConversionMaxBitrateMbps = 8 }.AsModern()));
    }
}
