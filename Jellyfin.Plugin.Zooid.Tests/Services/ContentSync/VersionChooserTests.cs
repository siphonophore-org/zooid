using System;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// Version choices must keep the best files by the rule, never trade back and forth, and never drop what must stay.
/// </summary>
public class VersionChooserTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private static VersionCandidate V(string id, int height = 1080, long size = 1000, bool held = false, int days = 30, int rank = 0, HdrKind hdr = HdrKind.Sdr, long bitrate = 10_000_000, bool self = false, bool edited = false, bool playing = false, int addedDaysAgo = 100) =>
        new(id, size, new MediaQuality(height, hdr, bitrate, 6, false), Now.AddDays(-addedDaysAgo), rank, held, held ? Now.AddDays(-days) : null, self, edited, playing);

    /// <summary>
    /// Highest quality takes the 4K offer over a held 1080p that has stayed a week.
    /// True: upgrades happen.
    /// False: a better file would never replace a worse one.
    /// </summary>
    [Fact]
    public void Choose_HigherResolutionOffer_Replaces()
    {
        var keep = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("hd", held: true), V("uhd", height: 2160) }, 1, Now);

        Assert.Equal(new[] { "uhd" }, keep);
    }

    /// <summary>
    /// A held file newer than a week stays, even against a better offer.
    /// True: two servers cannot trade versions back and forth.
    /// False: a flip-flop would cost a download each sync.
    /// </summary>
    [Fact]
    public void Choose_HeldUnderAWeek_Stays()
    {
        var keep = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("hd", held: true, days: 2), V("uhd", height: 2160) }, 1, Now);

        Assert.Equal(new[] { "hd" }, keep);
    }

    /// <summary>
    /// A tie keeps the held file.
    /// True: an equal encode never replaces what is here.
    /// False: equal files would churn.
    /// </summary>
    [Fact]
    public void Choose_Tie_KeepsHeld()
    {
        var keep = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("offer", bitrate: 10_100_000), V("held", held: true) }, 1, Now);

        Assert.Equal(new[] { "held" }, keep);
    }

    /// <summary>
    /// A bitrate only 5% higher is a tie, and 50% higher wins.
    /// True: near-identical encodes do not swap.
    /// False: tiny bitrate gaps would trigger downloads.
    /// </summary>
    [Fact]
    public void Choose_BitrateBand()
    {
        Assert.Equal(new[] { "held" }, VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("held", held: true), V("plus5", bitrate: 10_500_000) }, 1, Now));
        Assert.Equal(new[] { "plus50" }, VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("held", held: true), V("plus50", bitrate: 15_000_000) }, 1, Now));
    }

    /// <summary>
    /// A playing or hand-edited file is never replaced.
    /// True: a viewer is never cut off and a user's file is never overwritten.
    /// False: playback would break or edits would be lost.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Choose_PlayingOrEdited_Stays(bool playing, bool edited)
    {
        var keep = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("held", held: true, playing: playing, edited: edited), V("uhd", height: 2160) }, 1, Now);

        Assert.Equal(new[] { "held" }, keep);
    }

    /// <summary>
    /// A version that came from this server is never taken back.
    /// True: no loop brings a file home.
    /// False: a file could circle back.
    /// </summary>
    [Fact]
    public void Choose_CameFromHere_Skipped()
    {
        var keep = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("held", held: true), V("mine", height: 2160, self: true) }, 1, Now);

        Assert.Equal(new[] { "held" }, keep);
    }

    /// <summary>
    /// Smallest, Newest, and Ranked each pick by their own measure.
    /// True: each rule means what it says.
    /// False: a path would keep the wrong file.
    /// </summary>
    [Fact]
    public void Choose_OtherRules()
    {
        var offers = new[] { V("big", size: 9000, rank: 0, addedDaysAgo: 50), V("small", size: 10, rank: 2, addedDaysAgo: 90), V("new", size: 500, rank: 1, addedDaysAgo: 1) };

        Assert.Equal(new[] { "small" }, VersionChooser.Choose(VersionRule.Smallest, offers, 1, Now));
        Assert.Equal(new[] { "new" }, VersionChooser.Choose(VersionRule.Newest, offers, 1, Now));
        Assert.Equal(new[] { "big" }, VersionChooser.Choose(VersionRule.Ranked, offers, 1, Now));
    }

    /// <summary>
    /// Keep what I have never replaces a held file.
    /// True: the first arrival stays.
    /// False: the rule would act like another.
    /// </summary>
    [Fact]
    public void Choose_KeepWhatIHave_KeepsHeld()
    {
        var keep = VersionChooser.Choose(VersionRule.KeepWhatIHave, new[] { V("uhd", height: 2160), V("held", held: true) }, 1, Now);

        Assert.Equal(new[] { "held" }, keep);
    }

    /// <summary>
    /// With two slots, the best two are kept, best first.
    /// True: a path keeps a 4K and a 1080p side by side.
    /// False: multiple versions would not work.
    /// </summary>
    [Fact]
    public void Choose_TwoSlots_BestTwo()
    {
        var keep = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("sd", height: 480), V("uhd", height: 2160), V("hd", height: 1080) }, 2, Now);

        Assert.Equal(new[] { "uhd", "hd" }, keep);
    }

    /// <summary>
    /// The choice does not depend on the order versions arrive in.
    /// True: two runs over the same offers agree.
    /// False: the kept file could flip between runs.
    /// </summary>
    [Fact]
    public void Choose_OrderIndependent()
    {
        var a = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("x"), V("y"), V("z") }, 1, Now);
        var b = VersionChooser.Choose(VersionRule.HighestQuality, new[] { V("z"), V("x"), V("y") }, 1, Now);

        Assert.Equal(a, b);
    }
}
