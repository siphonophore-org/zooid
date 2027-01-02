using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Sources;

namespace Jellyfin.Plugin.Zooid.Services.Sources;

/// <summary>
/// Decides which server of the pool gives this one a file, for downloads and streams alike.
/// It picks where the bytes come from and nothing else. Which original a file here follows never changes with it.
/// </summary>
public static class SourceDecisionEngine
{
    /// <summary>
    /// Orders the servers, best first. Full ones are left out, and one that rates this server None is tried only when nothing else can serve.
    /// Then come speed for a stream, the wanted format, the fallback, and the score.
    /// </summary>
    /// <param name="options">What each server can give.</param>
    /// <param name="need">What the file is wanted for.</param>
    /// <returns>The order to try them in.</returns>
    public static IReadOnlyList<SourceOption> Order(IEnumerable<SourceOption> options, SourceNeed need)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(need);
        return options
            .Where(o => o.Room > 0 && (need.Converted || o.File is SourceFile.Original or SourceFile.Convertible))
            .OrderBy(o => o.Rating == ReaderRating.None)
            .ThenBy(o => need.Streaming && o.TooSlow)
            .ThenBy(o => FormatStep(o, need))
            .ThenBy(o => FallbackStep(o, need))
            .ThenByDescending(o => Score(o, need))
            .ThenBy(o => o.Load)
            .ThenByDescending(o => o.IsOwnServer)
            .ThenByDescending(o => o.Room)
            .ThenBy(o => o.ServerId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Scores a server by both rankings, and for a stream by how busy it is.
    /// </summary>
    /// <param name="option">The server.</param>
    /// <param name="need">What the file is wanted for.</param>
    /// <returns>Its rating of this server (High 9, Medium 6, Low 3), plus its rank here (top 3, second 2, the rest 1), plus for a stream 6 when idle and 2 less for each thing it is busy with. A download can wait, so work only breaks its ties.</returns>
    public static int Score(SourceOption option, SourceNeed need)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(need);
        var rating = option.Rating switch
        {
            ReaderRating.High => 9,
            ReaderRating.Medium => 6,
            ReaderRating.Low => 3,
            _ => 0,
        };
        var rank = option.RankIndex switch
        {
            0 => 3,
            1 => 2,
            _ => 1,
        };
        return rating + rank + (need.Streaming ? Math.Max(0, 6 - (2 * Math.Max(0, option.Load))) : 0);
    }

    /// <summary>Puts the wanted format first, then a server that makes it, then everything else alike.</summary>
    private static int FormatStep(SourceOption option, SourceNeed need) => !need.Converted ? 0 : option.File switch
    {
        SourceFile.MatchingCopy => 0,
        SourceFile.Convertible => 1,
        _ => 2,
    };

    /// <summary>Orders the files in no wanted format by the chosen fallback. One of unknown size comes after every known one.</summary>
    private static long FallbackStep(SourceOption option, SourceNeed need) => FormatStep(option, need) != 2 ? 0 : need.Fallback switch
    {
        SourceFallback.Closest => option.Misses,
        SourceFallback.FirstAvailable => option.RankIndex,
        _ when option.Size <= 0 => long.MaxValue,
        SourceFallback.SmallestFile => option.Size,
        _ => -option.Size,
    };
}
