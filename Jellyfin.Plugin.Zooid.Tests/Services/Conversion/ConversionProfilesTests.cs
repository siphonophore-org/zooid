using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>What each profile asks a source for.</summary>
public sealed class ConversionProfilesTests
{
    /// <summary>
    /// Each built-in profile is read.
    /// True: it asks for the codecs, container, and HDR it is described with.
    /// False: a profile would bring files its name does not promise.
    /// </summary>
    [Theory]
    [InlineData(ConversionProfile.Compatible, ConversionVideoCodec.Avc, ConversionAudioCodec.Aac, ConversionHdr.ToneMap)]
    [InlineData(ConversionProfile.Modern, ConversionVideoCodec.Hevc, ConversionAudioCodec.Ac3, ConversionHdr.KeepSimple)]
    [InlineData(ConversionProfile.Advanced, ConversionVideoCodec.Av1, ConversionAudioCodec.Eac3, ConversionHdr.KeepAll)]
    public void WishOf_BuiltIn(ConversionProfile profile, ConversionVideoCodec video, ConversionAudioCodec audio, ConversionHdr hdr)
    {
        var wish = ConversionProfiles.WishOf(new PluginConfiguration { ConversionProfile = profile, ConversionMaxHeight = 1080, ConversionMaxBitrateMbps = 12 })!;

        Assert.Equal((video, audio, hdr, ConversionContainer.Mp4), (wish.VideoCodec, wish.AudioCodec, wish.Hdr, wish.Container));
        Assert.Equal((1080, 12), (wish.MaxHeight, wish.MaxBitrateMbps));
        Assert.False(wish.KeepVideo);
    }

    /// <summary>
    /// Original is chosen, with and without a music format.
    /// True: nothing is asked for until music has a format, and videos are kept then.
    /// False: every file would take a question to the source, or choosing a music format would convert films.
    /// </summary>
    [Fact]
    public void WishOf_Original_AsksOnlyForMusic()
    {
        var config = new PluginConfiguration();
        Assert.Null(ConversionProfiles.WishOf(config));

        config.ConversionMusicFormat = ConversionMusicFormat.Mp3;
        var wish = ConversionProfiles.WishOf(config)!;
        Assert.True(wish.KeepVideo);
        Assert.Equal(ConversionMusicFormat.Mp3, wish.MusicFormat);
    }

    /// <summary>
    /// Custom is chosen.
    /// True: every choice made by hand is asked for.
    /// False: a custom setting would be ignored.
    /// </summary>
    [Fact]
    public void WishOf_Custom_UsesEveryChoice()
    {
        var wish = ConversionProfiles.WishOf(new PluginConfiguration
        {
            ConversionProfile = ConversionProfile.Custom,
            ConversionVideoCodec = ConversionVideoCodec.Av1,
            ConversionContainer = ConversionContainer.Mkv,
            ConversionHdr = ConversionHdr.ToneMap,
            ConversionAudioCodec = ConversionAudioCodec.Opus,
            ConversionMaxChannels = 2
        })!;

        Assert.Equal((ConversionVideoCodec.Av1, ConversionContainer.Mkv, ConversionHdr.ToneMap, ConversionAudioCodec.Opus, 2), (wish.VideoCodec, wish.Container, wish.Hdr, wish.AudioCodec, wish.MaxChannels));
    }

    /// <summary>
    /// The settings text is written for each built-in profile, for limits, and for music.
    /// True: it is the same for the same settings and differs for any other, and a kind that is not converted has none.
    /// False: a copy in the wrong format would pass for the right one, or the same film would be converted twice.
    /// </summary>
    [Fact]
    public void FormatText_TellsSettingsApart()
    {
        string? Text(PluginConfiguration config, bool song = false) => ConversionProfiles.FormatText(ConversionProfiles.WishOf(config), song);
        var profiles = new[] { ConversionProfile.Compatible, ConversionProfile.Modern, ConversionProfile.Advanced };

        Assert.Equal(3, profiles.Select(p => Text(new PluginConfiguration { ConversionProfile = p })).Distinct().Count(t => t is not null));
        Assert.Equal(Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern }), Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern, ConversionMusicFormat = ConversionMusicFormat.Mp3 }));
        Assert.NotEqual(Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern }), Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern, ConversionMaxHeight = 1080 }));
        Assert.NotEqual(Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern }), Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern, ConversionMaxBitrateMbps = 8 }));
        Assert.Null(Text(new PluginConfiguration { ConversionProfile = ConversionProfile.Modern }, song: true));
        Assert.Null(Text(new PluginConfiguration { ConversionMusicFormat = ConversionMusicFormat.Mp3 }));
        Assert.Equal("Mp3 128 kbps", Text(new PluginConfiguration { ConversionMusicFormat = ConversionMusicFormat.Mp3, ConversionMusicBitrateKbps = 128 }, song: true));
        Assert.Equal("Flac", Text(new PluginConfiguration { ConversionMusicFormat = ConversionMusicFormat.Flac, ConversionMusicBitrateKbps = 128 }, song: true));
    }
}
