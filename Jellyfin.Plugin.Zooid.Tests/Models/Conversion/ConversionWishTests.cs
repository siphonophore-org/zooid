using Jellyfin.Plugin.Zooid.Models.Conversion;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Conversion;

/// <summary>A wish comes from another server, so it is checked before it reaches ffmpeg.</summary>
public sealed class ConversionWishTests
{
    /// <summary>
    /// A wish arrives with numbers out of range, or a choice this version does not know.
    /// True: numbers are brought into range, and an unknown choice is refused.
    /// False: another server could ask for an encode that never ends.
    /// </summary>
    [Fact]
    public void Checked_LimitsNumbersAndRefusesUnknownChoices()
    {
        var safe = new ConversionWish { MaxBitrateMbps = 99999, MaxHeight = 1, MaxChannels = 99, MusicBitrateKbps = 9999 }.Checked()!;

        Assert.Equal((1000, 240, 8, 512), (safe.MaxBitrateMbps, safe.MaxHeight, safe.MaxChannels, safe.MusicBitrateKbps));
        Assert.Null(new ConversionWish { VideoCodec = (ConversionVideoCodec)99 }.Checked());
        Assert.Null(new ConversionWish { MusicFormat = (ConversionMusicFormat)99 }.Checked());
    }

    /// <summary>
    /// Two wishes are compared by their key.
    /// True: equal wishes share a key, and one different choice gives another.
    /// False: a server could be given a file made for another format.
    /// </summary>
    [Fact]
    public void Key_DiffersWithEachChoice()
    {
        Assert.Equal(new ConversionWish { MaxHeight = 720 }.Key(), new ConversionWish { MaxHeight = 720 }.Key());
        Assert.NotEqual(new ConversionWish { MaxHeight = 720 }.Key(), new ConversionWish { MaxHeight = 1080 }.Key());
        Assert.NotEqual(new ConversionWish().Key(), new ConversionWish { Hdr = ConversionHdr.KeepAll }.Key());
    }
}
