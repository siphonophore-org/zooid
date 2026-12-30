using System;
using Jellyfin.Plugin.Zooid.Models.History;

namespace Jellyfin.Plugin.Zooid.Services.History;

/// <summary>
/// Decides the state two servers should both hold for one file. The answer is the same whichever server asks.
/// </summary>
public static class HistoryMerge
{
    // A clear seen this long after the last sync counts, which allows for two clocks kept to the second.
    private static readonly TimeSpan ClockSlack = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Merges two states. A side that changed since the last agreement wins over one that did not, and the newest change wins when both did.
    /// A file with no history has no say unless someone was seen clearing it since, so a file Jellyfin added again never wipes the other server's history.
    /// </summary>
    /// <param name="agreed">The state both held after the last sync, or null for the first one.</param>
    /// <param name="agreedAt">When the two last agreed, or null for the first sync.</param>
    /// <param name="a">One server's state.</param>
    /// <param name="aAt">When that state changed, or null when that was not seen.</param>
    /// <param name="b">The other server's state.</param>
    /// <param name="bAt">When the other state changed, or null.</param>
    /// <returns>The state both should hold.</returns>
    public static HistoryState Merge(HistoryState? agreed, DateTime? agreedAt, HistoryState a, DateTime? aAt, HistoryState b, DateTime? bAt)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var winner = Winner(agreed, agreedAt, a, aAt, b, bAt);
        // Two watched states that both changed keep the higher count, so no play is lost.
        var bothChanged = a.Played && b.Played && (agreed is null || (!SamePlays(a, agreed) && !SamePlays(b, agreed)));
        return winner with { PlayCount = bothChanged ? Math.Max(a.PlayCount, b.PlayCount) : winner.PlayCount, Favorite = Favorite(agreed?.Favorite, a.Favorite, b.Favorite) };
    }

    /// <summary>
    /// Compares two states and leaves favorites out, with dates to the second.
    /// </summary>
    /// <param name="a">One state.</param>
    /// <param name="b">The other state.</param>
    /// <returns><c>true</c> when the plays match.</returns>
    public static bool SamePlays(HistoryState a, HistoryState b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Played == b.Played && a.PlayCount == b.PlayCount && a.PositionTicks == b.PositionTicks && Seconds(a.LastPlayed) == Seconds(b.LastPlayed);
    }

    /// <summary>
    /// Compares two states, with dates to the second. A favorite mark either side leaves out matches anything.
    /// </summary>
    /// <param name="a">One state.</param>
    /// <param name="b">The other state.</param>
    /// <returns><c>true</c> when they match.</returns>
    public static bool Same(HistoryState a, HistoryState b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return SamePlays(a, b) && (a.Favorite is null || b.Favorite is null || a.Favorite == b.Favorite);
    }

    /// <summary>
    /// Checks for a state that says nothing, as every file starts out.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <returns><c>true</c> when nobody touched the file.</returns>
    public static bool IsUntouched(HistoryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return SamePlays(state, HistoryState.Untouched) && state.Favorite != true;
    }

    private static HistoryState Winner(HistoryState? agreed, DateTime? agreedAt, HistoryState a, DateTime? aAt, HistoryState b, DateTime? bAt)
    {
        if (SamePlays(a, b))
        {
            return a;
        }

        if (IsBlank(a, aAt, agreedAt))
        {
            return b;
        }

        if (IsBlank(b, bAt, agreedAt))
        {
            return a;
        }

        if (agreed is not null && SamePlays(a, agreed))
        {
            return b;
        }

        if (agreed is not null && SamePlays(b, agreed))
        {
            return a;
        }

        return Newer(a, aAt, b, bAt) ? a : b;
    }

    private static bool IsBlank(HistoryState state, DateTime? changedAt, DateTime? agreedAt)
        => SamePlays(state, HistoryState.Untouched) && (changedAt is not { } at || (agreedAt is { } synced && at <= synced - ClockSlack));

    private static bool Newer(HistoryState a, DateTime? aAt, HistoryState b, DateTime? bAt)
    {
        var order = Seconds(aAt ?? a.LastPlayed).CompareTo(Seconds(bAt ?? b.LastPlayed));
        order = order != 0 ? order : a.Played.CompareTo(b.Played);
        order = order != 0 ? order : a.PlayCount.CompareTo(b.PlayCount);
        order = order != 0 ? order : a.PositionTicks.CompareTo(b.PositionTicks);
        return (order != 0 ? order : Seconds(a.LastPlayed).CompareTo(Seconds(b.LastPlayed))) > 0;
    }

    private static bool? Favorite(bool? agreed, bool? a, bool? b)
    {
        if (a is null || b is null)
        {
            return null;
        }

        return a == b || agreed is null ? a.Value || b.Value : !agreed.Value;
    }

    private static long Seconds(DateTime? time) => (time?.Ticks ?? 0) / TimeSpan.TicksPerSecond;
}
