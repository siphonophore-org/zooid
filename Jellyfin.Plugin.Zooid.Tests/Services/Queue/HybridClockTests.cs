using System;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// The hybrid clock must stamp each edit later than every stamp before it, even behind a slow wall clock.
/// </summary>
public class HybridClockTests
{
    /// <summary>
    /// Two stamps in the same millisecond still order.
    /// True: quick edits keep their order.
    /// False: the second edit could lose to the first.
    /// </summary>
    [Fact]
    public void Next_SameMillisecond_StillLater()
    {
        var clock = new HybridClock(new ManualTimeProvider(), () => "a");

        var first = clock.Next();
        var second = clock.Next();

        Assert.True(second > first);
    }

    /// <summary>
    /// After seeing a stamp from a server with a fast clock, the next local stamp is later still.
    /// True: an edit made after receiving one wins over it, whatever the clocks say.
    /// False: a Pi with a slow clock could never win an edit.
    /// </summary>
    [Fact]
    public void Observe_FastRemote_NextIsLater()
    {
        var time = new ManualTimeProvider();
        var clock = new HybridClock(time, () => "slow");
        var remote = new HybridStamp(time.GetUtcNow().AddHours(1).ToUnixTimeMilliseconds(), 5, "fast");

        clock.Observe(remote);

        Assert.True(clock.Next() > remote);
    }

    /// <summary>
    /// A stamp round trips through text, and the text sorts like the stamp.
    /// True: stamps can be stored and compared as text.
    /// False: a stored stamp could read back wrong.
    /// </summary>
    [Fact]
    public void ToStringParse_RoundTripsAndSorts()
    {
        var early = new HybridStamp(1000, 2, "b");
        var late = new HybridStamp(1000, 10, "a");

        Assert.Equal(early, HybridStamp.Parse(early.ToString()));
        Assert.True(string.CompareOrdinal(early.ToString(), late.ToString()) < 0);
        Assert.Null(HybridStamp.Parse("junk"));
    }

    /// <summary>
    /// Equal wall and counter fall back to the server ID.
    /// True: two servers never tie.
    /// False: a tie would leave servers disagreeing.
    /// </summary>
    [Fact]
    public void CompareTo_TieBreaksOnServer()
    {
        Assert.True(new HybridStamp(1, 1, "b") > new HybridStamp(1, 1, "a"));
    }
}
