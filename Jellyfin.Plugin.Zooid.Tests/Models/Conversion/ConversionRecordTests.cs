using Jellyfin.Plugin.Zooid.Models.Conversion;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Conversion;

/// <summary>The record of a conversion, as the database keeps it and as another server sends it.</summary>
public sealed class ConversionRecordTests
{
    /// <summary>
    /// A record is kept and read back.
    /// True: it is the same one, also with the sign that parts it in its format.
    /// False: a copy would lose what it was made from at the next start.
    /// </summary>
    [Fact]
    public void Parse_ReadsWhatItWrote()
    {
        var record = new ConversionRecord(9123456789, "Hevc | Ac3");

        Assert.Equal(record, ConversionRecord.Parse(record.ToString()));
    }

    /// <summary>
    /// The text is missing, cut short, or not a record.
    /// True: there is no record, so the copy is never used as one of this original.
    /// False: a made-up size could match an original.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("5")]
    [InlineData("5|")]
    [InlineData("0|x")]
    [InlineData("-5|x")]
    [InlineData("x|y")]
    [InlineData("5|a\nb")]
    public void Parse_RefusesAnythingElse(string? text) => Assert.Null(ConversionRecord.Parse(text));

    /// <summary>
    /// Another server sends a format of any length.
    /// True: one over the limit does not count.
    /// False: a server could fill the database here.
    /// </summary>
    [Fact]
    public void IsValid_LimitsTheFormat()
    {
        Assert.True(new ConversionRecord(1, new string('x', ConversionRecord.MostFormat)).IsValid);
        Assert.False(new ConversionRecord(1, new string('x', ConversionRecord.MostFormat + 1)).IsValid);
        Assert.False(new ConversionRecord(1, null!).IsValid);
    }
}
