using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Sources;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Sources;

/// <summary>Which server of the pool gives a file, for downloads and for streams.</summary>
public sealed class SourceDecisionEngineTests
{
    private static readonly SourceNeed Stream = new(true);
    private static readonly SourceNeed Download = new(false);
    private static readonly SourceNeed Converted = new(false, true);

    private static SourceOption O(string id, ReaderRating rating = ReaderRating.Medium, int rank = 0, bool own = false, long room = 10, int load = 0, SourceFile file = SourceFile.Original, long size = 0, bool slow = false, int misses = 0)
        => new(id, rating, rank, own, room, load, file, size, slow, misses);

    private static string Order(SourceNeed need, params SourceOption[] options) => string.Concat(SourceDecisionEngine.Order(options, need).Select(o => o.ServerId));

    /// <summary>
    /// A has the original, and C and D hold it converted with other settings. One of them, or A, then gives the wanted format.
    /// True: a copy in the wanted format comes first, then a server that converts, and only then the fallback.
    /// False: files would be converted again for nothing, or arrive in a format nobody asked for.
    /// </summary>
    [Fact]
    public void Converted_FormatThenConvertingThenFallback()
    {
        var a = O("A", own: true, size: 20);
        var c = O("C", rank: 1, file: SourceFile.OtherCopy, size: 5);
        var d = O("D", rank: 2, file: SourceFile.OtherCopy, size: 3);

        Assert.Equal("D", Order(Converted, a, c, d with { File = SourceFile.MatchingCopy })[..1]);
        Assert.Equal("DA", Order(Converted, a with { File = SourceFile.Convertible }, c, d with { File = SourceFile.MatchingCopy })[..2]);
        Assert.Equal("A", Order(Converted with { Fallback = SourceFallback.SmallestFile }, a with { File = SourceFile.Convertible }, c, d)[..1]);
        Assert.Equal("ACD", Order(Converted with { Fallback = SourceFallback.HighestQuality }, a, c, d));
        Assert.Equal("DCA", Order(Converted with { Fallback = SourceFallback.SmallestFile }, a, c, d));
        Assert.Equal("ACD", Order(Converted, a, c, d));
        Assert.Equal("CAD", Order(Converted, a, c with { Rating = ReaderRating.High }, d));
    }

    /// <summary>
    /// A, B, and C hold files with more and fewer differences from the wanted format, and C ranks highest but is the busiest and rated lowest.
    /// True: Closest takes the one with the fewest, ties go by score, and First available takes the highest ranked whatever it has.
    /// False: the fallback would be the same whatever is chosen.
    /// </summary>
    [Fact]
    public void Fallback_ClosestAndFirstAvailable()
    {
        var a = O("A", rank: 2, file: SourceFile.OtherCopy, misses: 1);
        var b = O("B", rank: 1, own: true, misses: 2);
        var c = O("C", ReaderRating.Low, 0, load: 5, file: SourceFile.OtherCopy, misses: int.MaxValue);

        Assert.Equal("ABC", Order(Converted, c, b, a));
        Assert.Equal("BAC", Order(Converted, c, b with { Misses = 1 }, a));
        Assert.Equal("CBA", Order(Converted with { Fallback = SourceFallback.FirstAvailable }, a, b, c));
        Assert.Equal("BAC", Order(Download, a with { File = SourceFile.Original }, b, c with { File = SourceFile.Original }));
    }

    /// <summary>
    /// This server wants originals, and only converted copies or a converted copy and the original are there.
    /// True: no converted copy is ever an option.
    /// False: a converted copy would arrive as the original, and spread from here as one.
    /// </summary>
    [Fact]
    public void Original_NeverTakesAConvertedCopy()
    {
        var copies = new[] { O("C", ReaderRating.High, file: SourceFile.MatchingCopy, size: 1), O("D", ReaderRating.High, file: SourceFile.OtherCopy, size: 1) };

        foreach (var need in new[] { Stream, Download, Stream with { Fallback = SourceFallback.SmallestFile }, Download with { Fallback = SourceFallback.SmallestFile } })
        {
            Assert.Empty(SourceDecisionEngine.Order(copies, need));
            Assert.Equal("A", Order(need, copies.Append(O("A", ReaderRating.Low, 9, load: 50, size: 99)).ToArray()));
        }
    }

    /// <summary>
    /// A busy server ranks above an idle one.
    /// True: a stream goes to the idle one, a download stays with the rank, and work breaks a download's tie.
    /// False: someone would watch a stuttering film, or downloads would wander from the ranked server.
    /// </summary>
    [Fact]
    public void Work_CountsForStreams_AndBreaksTiesForDownloads()
    {
        var busy = O("busy ", ReaderRating.High, 0, true, load: 3);
        var idle = O("idle ", ReaderRating.Medium, 1);

        Assert.Equal("idle busy ", Order(Stream, busy, idle));
        Assert.Equal("busy idle ", Order(Download, busy, idle));
        Assert.Equal("y x ", Order(Download, O("x ", load: 1), O("y ")));
    }

    /// <summary>
    /// The best ranked server sends less than the film needs.
    /// True: a stream goes elsewhere while it can, and a download does not mind.
    /// False: the film would stop to load again and again.
    /// </summary>
    [Fact]
    public void Slow_IsLastForStreams()
    {
        var slow = O("slow ", ReaderRating.High, own: true, slow: true);
        var fast = O("fast ", ReaderRating.Low, 5, load: 2);

        Assert.Equal("fast slow ", Order(Stream, slow, fast));
        Assert.Equal("slow fast ", Order(Download, slow, fast));
        Assert.Equal("fast slow ", Order(Stream with { Converted = true }, slow with { File = SourceFile.MatchingCopy }, fast));
    }

    /// <summary>
    /// A source that rates this server Low stands beside one that rates it Medium, one that rates it None, and a full one.
    /// True: the lower rating hands work on, None is the last resort, and a full server is never asked.
    /// False: ratings would change nothing, or plays would be refused at a full server.
    /// </summary>
    [Fact]
    public void Ratings_HandWorkOn()
    {
        var order = Order(Stream, O("none ", ReaderRating.None, own: true), O("low ", ReaderRating.Low), O("medium ", rank: 2), O("full ", ReaderRating.High, room: 0));

        Assert.Equal("medium low none ", order);
        Assert.Equal("low none ", Order(Stream with { Converted = true }, O("none ", ReaderRating.None, file: SourceFile.MatchingCopy), O("low ", ReaderRating.Low, 5, load: 9)));
    }

    /// <summary>
    /// Servers are alike in every way, in any order they are asked in.
    /// True: the file's own server wins, and the order is always the same.
    /// False: two scans could pick different servers and move a file back and forth.
    /// </summary>
    [Fact]
    public void Ties_AreStable()
    {
        var options = new[] { O("b"), O("c"), O("a"), O("o", own: true) };

        Assert.Equal("oabc", Order(Stream, options));
        Assert.Equal("oabc", Order(Stream, options.Reverse().ToArray()));
        Assert.Equal("oabc", Order(Converted with { Fallback = SourceFallback.HighestQuality }, options));
    }

    /// <summary>
    /// The scores add up as documented.
    /// True: the page's explanation matches the code.
    /// False: the docs would mislead.
    /// </summary>
    [Fact]
    public void Score_Adds()
    {
        Assert.Equal(9 + 3 + 6, SourceDecisionEngine.Score(O("x", ReaderRating.High), Stream));
        Assert.Equal(3 + 1 + 4, SourceDecisionEngine.Score(O("x", ReaderRating.Low, 7, load: 1), Stream));
        Assert.Equal(6 + 2, SourceDecisionEngine.Score(O("x", rank: 1, load: 9), Stream));
        Assert.Equal(6 + 2, SourceDecisionEngine.Score(O("x", rank: 1, load: 9), Download));
    }

    /// <summary>
    /// A file of unknown size stands beside known ones.
    /// True: it comes after them, whichever size is preferred.
    /// False: an unknown size would pass for the smallest file.
    /// </summary>
    [Fact]
    public void Size_UnknownComesLast()
    {
        var options = new[] { O("u", ReaderRating.High), O("k", size: 5) };

        Assert.Equal("ku", Order(Converted with { Fallback = SourceFallback.SmallestFile }, options));
        Assert.Equal("ku", Order(Converted with { Fallback = SourceFallback.HighestQuality }, options));
    }
}
