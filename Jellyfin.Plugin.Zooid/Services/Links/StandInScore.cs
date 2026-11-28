using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Links;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Orders the servers that could serve a play by their rating of this server, this server's rank of them, and their free slots.
/// A server that rates this one None is tried only when nothing else can serve.
/// </summary>
public static class StandInScore
{
    /// <summary>
    /// Scores one candidate.
    /// </summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns>Rating points (High 9, Medium 6, Low 3), which outweigh rank so a lower rating hands plays on, plus rank points (top 3, second 2, the rest 1) plus slot points (idle 2, room 1).</returns>
    public static int Score(StandInCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var rating = candidate.Rating switch
        {
            ReaderRating.High => 9,
            ReaderRating.Medium => 6,
            ReaderRating.Low => 3,
            _ => 0,
        };
        var rank = candidate.RankIndex switch
        {
            0 => 3,
            1 => 2,
            _ => 1,
        };
        var slots = candidate.OpenPlays == 0 ? 2 : 1;
        return rating + rank + slots;
    }

    /// <summary>
    /// Orders candidates best first. Full servers are left out, and None ratings come last.
    /// </summary>
    /// <param name="candidates">The candidates.</param>
    /// <returns>The order to try them in.</returns>
    public static IReadOnlyList<StandInCandidate> Order(IEnumerable<StandInCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates
            .Where(c => c.Room > 0)
            .OrderBy(c => c.Rating == ReaderRating.None)
            .ThenByDescending(Score)
            .ThenByDescending(c => c.IsOwnServer)
            .ThenBy(c => c.OpenPlays)
            .ThenByDescending(c => c.BytesPerSecond)
            .ThenBy(c => c.ServerId, StringComparer.Ordinal)
            .ToList();
    }
}
