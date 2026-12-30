using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.History;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.History;

/// <summary>
/// The merge must pick the state a person last left, the same way on both servers.
/// </summary>
public sealed class HistoryMergeTests
{
    private static readonly DateTime Noon = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly HistoryState Blank = HistoryState.Untouched;
    private static readonly HistoryState Watched = new(true, 1, 0, Noon, null);
    private static readonly HistoryState Halfway = new(false, 0, 500, Noon.AddDays(1), null);

    /// <summary>
    /// On a first sync a file nobody touched takes the other server's state, whichever side it is on.
    /// True: a new user here gets their history from there.
    /// False: a blank user would wipe the history of the one they are matched with.
    /// </summary>
    [Fact]
    public void Merge_FirstSyncWithBlank_KeepsHistory()
    {
        Assert.Equal(Watched, HistoryMerge.Merge(null, null, Blank, null, Watched, null));
        Assert.Equal(Watched, HistoryMerge.Merge(null, null, Watched, null, Blank, null));
    }

    /// <summary>
    /// The side that changed since the last agreement wins, even with an older date.
    /// True: marking a film unwatched carries over.
    /// False: the other server would mark it watched again.
    /// </summary>
    [Fact]
    public void Merge_OneSideChanged_TakesTheChange()
    {
        Assert.Equal(Blank, HistoryMerge.Merge(Watched, Noon, Blank, Noon.AddHours(1), Watched, Noon));
        Assert.Equal(Halfway, HistoryMerge.Merge(Watched, Noon, Watched, null, Halfway, null));
    }

    /// <summary>
    /// A blank state nobody was seen clearing since the last sync gives way, as does one whose only change is older than that sync.
    /// True: a file Jellyfin added again gets its history back.
    /// False: adding a file again would erase the history on every server.
    /// </summary>
    [Fact]
    public void Merge_BlankWithoutAClear_IsRestored()
    {
        Assert.Equal(Watched, HistoryMerge.Merge(Watched, Noon, Blank, null, Watched, null));
        Assert.Equal(Watched, HistoryMerge.Merge(Watched, Noon, Blank, Noon.AddMinutes(-5), Watched, null));
    }

    /// <summary>
    /// When both changed, the newest change wins, and two watched states keep the higher play count.
    /// True: the last thing a person did stands.
    /// False: an old play would undo a new one, or plays would be lost.
    /// </summary>
    [Fact]
    public void Merge_BothChanged_NewestWins()
    {
        Assert.Equal(Blank, HistoryMerge.Merge(Watched, Noon, Halfway, Noon.AddHours(1), Blank, Noon.AddHours(2)));
        var older = new HistoryState(true, 5, 0, Noon, null);
        var newer = new HistoryState(true, 2, 0, Noon.AddDays(3), null);
        Assert.Equal(newer with { PlayCount = 5 }, HistoryMerge.Merge(null, null, older, null, newer, null));
    }

    /// <summary>
    /// A favorite follows whichever side changed it, starts out as either side's, and is left alone when one side does not sync favorites.
    /// True: favorites carry over both ways without coming back.
    /// False: a removed favorite would return, or a server that opted out would change.
    /// </summary>
    [Fact]
    public void Merge_Favorite_FollowsTheChange()
    {
        static bool? Fav(bool? agreed, bool? a, bool? b) => HistoryMerge.Merge(agreed is null ? null : Blank with { Favorite = agreed }, Noon, Blank with { Favorite = a }, null, Blank with { Favorite = b }, null).Favorite;

        Assert.True(Fav(null, true, false));
        Assert.False(Fav(true, false, true));
        Assert.True(Fav(false, false, true));
        Assert.Null(Fav(true, null, true));
    }

    /// <summary>
    /// Swapping the two sides gives the same state for every mix of states, times, and agreements.
    /// True: two servers that both sync a pair of users settle on one state.
    /// False: each would keep undoing the other.
    /// </summary>
    [Fact]
    public void Merge_Swapped_IsTheSame()
    {
        var states = new[] { Blank, Watched, Halfway, Watched with { PlayCount = 3 }, Halfway with { Played = true, PlayCount = 2 }, Watched with { LastPlayed = null }, Blank with { PositionTicks = 9 } };
        var times = new DateTime?[] { null, Noon.AddDays(-1), Noon.AddDays(2) };
        var cases = from agreed in states.Append(null) from a in states from b in states from aAt in times from bAt in times select (agreed, a, b, aAt, bAt);
        Assert.All(cases, c => Assert.True(HistoryMerge.Same(
            HistoryMerge.Merge(c.agreed, c.agreed is null ? null : Noon, c.a, c.aAt, c.b, c.bAt),
            HistoryMerge.Merge(c.agreed, c.agreed is null ? null : Noon, c.b, c.bAt, c.a, c.aAt))));
    }
}
