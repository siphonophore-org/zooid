using Jellyfin.Plugin.Zooid.Models.Conversion;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Conversion;

/// <summary>A wish comes from another server, so it is checked before it reaches ffmpeg.</summary>
public sealed class ConversionWishTests
{
    /// <summary>
    /// A wish arrives with numbers out of range, a choice this version does not know, or one it cannot convert to.
    /// True: numbers are brought into range, and such a choice is refused.
    /// False: another server could ask for an encode that never ends, or one ffmpeg has no encoder for.
    /// </summary>
    [Fact]
    public void Checked_LimitsNumbersAndRefusesUnknownChoices()
    {
        var safe = new ConversionWish { MaxBitrateMbps = 99999, MaxHeight = 1, MaxChannels = 99, MusicBitrateKbps = 9999 }.Checked()!;

        Assert.Equal((1000, 240, 8, 512), (safe.MaxBitrateMbps, safe.MaxHeight, safe.MaxChannels, safe.MusicBitrateKbps));
        Assert.Null(new ConversionWish { VideoCodec = (ConversionVideoCodec)99 }.Checked());
        Assert.Null(new ConversionWish { VideoCodecs = [(ConversionVideoCodec)99] }.Checked());
        Assert.Null(new ConversionWish { AudioCodecs = [(ConversionAudioCodec)99] }.Checked());
        Assert.Null(new ConversionWish { Container = ConversionContainer.Avi }.Checked());
        Assert.Null(new ConversionWish { VideoCodec = ConversionVideoCodec.Vp9 }.Checked());
        Assert.Null(new ConversionWish { AudioCodec = ConversionAudioCodec.Dts }.Checked());
        Assert.Null(new ConversionWish { MusicFormat = ConversionMusicFormat.Alac }.Checked());
        Assert.Empty(new ConversionWish { VideoCodecs = null! }.Checked()!.VideoCodecs);
    }

    /// <summary>
    /// A list leaves out what the rest is converted to, and another list is empty.
    /// True: what is made is always taken, and an empty list still takes everything.
    /// False: a converted file would not fit its own profile and be converted for good.
    /// </summary>
    [Fact]
    public void Checked_WhatIsMadeIsTaken()
    {
        var wish = new ConversionWish { VideoCodecs = [ConversionVideoCodec.Vp9], VideoCodec = ConversionVideoCodec.Av1, Hdr = [ConversionHdr.Hlg] }.Checked()!;

        Assert.Equal([ConversionVideoCodec.Av1, ConversionVideoCodec.Vp9], wish.VideoCodecs);
        Assert.Equal([ConversionHdr.Sdr, ConversionHdr.Hlg], wish.Hdr);
        Assert.Empty(wish.Containers);
    }

    /// <summary>
    /// Two wishes are compared by their key.
    /// True: equal wishes share a key, and one different choice gives another.
    /// False: a server could be given a file made for another format.
    /// </summary>
    [Fact]
    public void Key_DiffersWithEachChoice()
    {
        var wishes = new[]
        {
            new ConversionWish(), new ConversionWish { MaxHeight = 720 }, new ConversionWish { MaxHeight = 1080 }, new ConversionWish { Hdr = [ConversionHdr.Sdr] },
            new ConversionWish { VideoCodecs = [ConversionVideoCodec.Hevc] }, new ConversionWish { Containers = [ConversionContainer.Mkv] }, new ConversionWish { MusicFormats = [ConversionMusicFormat.Opus] }
        };

        Assert.Equal(wishes.Length, System.Linq.Enumerable.Count(System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(wishes, w => w.Key()))));
        Assert.Equal(
            new ConversionWish { AudioCodecs = [ConversionAudioCodec.Ac3, ConversionAudioCodec.Eac3] }.Checked()!.Key(),
            new ConversionWish { AudioCodecs = [ConversionAudioCodec.Eac3, ConversionAudioCodec.Ac3, ConversionAudioCodec.Aac, ConversionAudioCodec.Ac3] }.Checked()!.Key());
    }
}
