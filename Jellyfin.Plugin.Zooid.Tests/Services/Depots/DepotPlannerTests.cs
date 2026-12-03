using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// The planner must spread titles across depots, give each a first holder before any second, and swap slowly.
/// </summary>
public class DepotPlannerTests
{
    private const long G = 1_000_000_000;
    private static readonly DateTime Now = new(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);

    private static PlanTitle T(string id, double newness = 0, double watching = 0, bool series = false, long bytes = 10 * G, int elsewhere = 0) =>
        new(id, bytes, series, newness, watching, elsewhere);

    private static PlanDepot D(string id, long pool, IEnumerable<string>? held = null, DateTime? film = null, DateTime? series = null, IEnumerable<string>? playing = null) =>
        new(id, pool, new HashSet<string>(held ?? Array.Empty<string>()), new HashSet<string>(playing ?? Array.Empty<string>()), film, series);

    /// <summary>
    /// A depot is only given titles it links, so it can fill them.
    /// True: every planned title has a holder that can fetch it.
    /// False: a title could land on a depot that has no link to fill it from, and nobody would hold it.
    /// </summary>
    [Fact]
    public void Plan_OnlyWhatADepotLinks()
    {
        var titles = new[] { T("a", newness: 1), T("b", newness: 0.5) };
        var depots = new[] { D("x", 100 * G) with { CanFill = new HashSet<string> { "a" } }, D("y", 100 * G) with { CanFill = new HashSet<string>() } };

        var plan = DepotPlanner.Plan(titles, depots, 1, Now);

        Assert.Equal(new[] { ("x", "a") }, plan.Fills.ToArray());
    }

    /// <summary>
    /// A depot's own word on how full it is counts, even for titles this plan does not know.
    /// True: a depot full of other titles is not handed more.
    /// False: a depot would be planned past its room.
    /// </summary>
    [Fact]
    public void Plan_UsedBytes_Counts()
    {
        var plan = DepotPlanner.Plan(new[] { T("a") }, new[] { D("x", 15 * G) with { UsedBytes = 10 * G } }, 1, Now);

        Assert.Empty(plan.Fills);
    }

    /// <summary>
    /// Two empty depots with room for half the titles each hold different titles.
    /// True: diversity comes first.
    /// False: both depots would fill with the same titles.
    /// </summary>
    [Fact]
    public void Plan_TwoDepots_HoldDifferentTitles()
    {
        var titles = Enumerable.Range(0, 10).Select(i => T("t" + i, newness: 1 - (i * 0.05))).ToList();
        var plan = DepotPlanner.Plan(titles, new[] { D("a", 50 * G), D("b", 50 * G) }, 2, Now);

        var a = plan.Fills.Where(f => f.DepotId == "a").Select(f => f.TitleId).ToHashSet();
        var b = plan.Fills.Where(f => f.DepotId == "b").Select(f => f.TitleId).ToHashSet();
        Assert.Equal(5, a.Count);
        Assert.Equal(5, b.Count);
        Assert.Empty(a.Intersect(b));
    }

    /// <summary>
    /// With room to spare, every title gets a second holder.
    /// True: overlap for backup follows diversity.
    /// False: spare room would sit empty.
    /// </summary>
    [Fact]
    public void Plan_SpareRoom_SecondHolders()
    {
        var titles = new[] { T("x"), T("y") };
        var plan = DepotPlanner.Plan(titles, new[] { D("a", 100 * G), D("b", 100 * G) }, 2, Now);

        Assert.Equal(4, plan.Fills.Count);
    }

    /// <summary>
    /// A title already held by a depot another manager runs counts toward its holders.
    /// True: managers do not all fill the same titles.
    /// False: every manager would double up.
    /// </summary>
    [Fact]
    public void Plan_HeldElsewhere_Counts()
    {
        var plan = DepotPlanner.Plan(new[] { T("x", elsewhere: 1) }, new[] { D("a", 100 * G) }, 1, Now);

        Assert.Empty(plan.Fills);
    }

    /// <summary>
    /// A full depot swaps one film a day for a better one, and no more.
    /// True: cycling is slow.
    /// False: a full depot would churn.
    /// </summary>
    [Fact]
    public void Plan_Full_SwapsOneFilmPerDay()
    {
        var titles = new[] { T("old1", newness: 0.0), T("old2", newness: 0.0), T("new1", newness: 1.0), T("new2", newness: 1.0) };
        var depot = D("a", 20 * G, held: new[] { "old1", "old2" });

        var plan = DepotPlanner.Plan(titles, new[] { depot }, 1, Now);
        var waited = DepotPlanner.Plan(titles, new[] { depot with { LastFilmSwapUtc = Now.AddHours(-2) } }, 1, Now);

        Assert.Single(plan.Fills);
        Assert.Single(plan.Drops);
        Assert.Empty(waited.Fills);
    }

    /// <summary>
    /// A swap is named as one, and a fill into empty room is not.
    /// True: a depot starts its swap wait only after it really swapped.
    /// False: every fill would hold back the next swap, or swaps would never wait.
    /// </summary>
    [Fact]
    public void Plan_Swaps_NameOnlyTheSwappedFill()
    {
        var titles = new[] { T("old1"), T("old2"), T("new1", newness: 1.0) };
        var full = DepotPlanner.Plan(titles, new[] { D("a", 20 * G, held: new[] { "old1", "old2" }) }, 1, Now);
        var empty = DepotPlanner.Plan(titles, new[] { D("a", 30 * G) }, 1, Now);

        Assert.Equal(new[] { ("a", "new1") }, full.Swaps);
        var swapOut = Assert.Single(full.SwapOuts!);
        Assert.Equal(("a", "new1"), (swapOut.DepotId, swapOut.InTitleId));
        Assert.Contains(("a", swapOut.OutTitleId), full.Drops);
        Assert.Equal(3, empty.Fills.Count);
        Assert.Empty(empty.Swaps);
        Assert.Empty(empty.SwapOuts!);
    }

    /// <summary>
    /// A series swaps at most once a month.
    /// True: big titles cycle slowest.
    /// False: a series could be swapped daily.
    /// </summary>
    [Fact]
    public void Plan_SeriesSwap_Monthly()
    {
        var titles = new[] { T("oldShow", series: true), T("newShow", newness: 1, series: true) };
        var depot = D("a", 10 * G, held: new[] { "oldShow" }, series: Now.AddDays(-10));

        Assert.Empty(DepotPlanner.Plan(titles, new[] { depot }, 1, Now).Fills);
        Assert.Single(DepotPlanner.Plan(titles, new[] { depot with { LastSeriesSwapUtc = Now.AddDays(-31) } }, 1, Now).Fills);
    }

    /// <summary>
    /// A playing title is never dropped.
    /// True: no viewer is cut off by a swap.
    /// False: a swap could end a play.
    /// </summary>
    [Fact]
    public void Plan_Playing_NeverDropped()
    {
        var titles = new[] { T("old"), T("new", newness: 1) };
        var plan = DepotPlanner.Plan(titles, new[] { D("a", 10 * G, held: new[] { "old" }, playing: new[] { "old" }) }, 1, Now);

        Assert.Empty(plan.Drops);
    }

    /// <summary>
    /// A title held by too many depots lets go from one, and a title no longer offered is dropped.
    /// True: extra copies free room, and stale files go.
    /// False: room would stay taken.
    /// </summary>
    [Fact]
    public void Plan_OverHeldAndGone_Dropped()
    {
        var plan = DepotPlanner.Plan(new[] { T("x") }, new[] { D("a", 100 * G, held: new[] { "x", "gone" }), D("b", 100 * G, held: new[] { "x" }) }, 1, Now);

        Assert.Contains(("a", "gone"), plan.Drops);
        Assert.Single(plan.Drops, d => d.TitleId == "x");
    }

    /// <summary>
    /// The plan is the same whatever order the inputs come in.
    /// True: two runs over the same state agree.
    /// False: depots would churn between runs.
    /// </summary>
    [Fact]
    public void Plan_OrderIndependent()
    {
        var titles = Enumerable.Range(0, 8).Select(i => T("t" + i, watching: i / 10.0)).ToList();
        var depots = new[] { D("a", 30 * G), D("b", 30 * G) };

        var one = DepotPlanner.Plan(titles, depots, 1, Now).Fills.OrderBy(f => f.TitleId).ToList();
        var two = DepotPlanner.Plan(titles.AsEnumerable().Reverse().ToList(), depots.Reverse().ToList(), 1, Now).Fills.OrderBy(f => f.TitleId).ToList();

        Assert.Equal(one, two);
    }
}
