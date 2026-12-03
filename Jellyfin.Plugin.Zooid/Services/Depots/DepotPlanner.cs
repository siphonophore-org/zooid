using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Depots;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Plans what every known holder keeps: the best titles by new, watching, and a little random, spread across holders by
/// rendezvous hashing so they hold different things, one holder per title before any second, and slow swaps once full.
/// </summary>
public static class DepotPlanner
{
    /// <summary>The weight of how new a title is.</summary>
    public const double NewWeight = 0.5;

    /// <summary>The weight of how much a title is watched.</summary>
    public const double WatchingWeight = 0.4;

    /// <summary>The weight of the monthly random pick.</summary>
    public const double RandomWeight = 0.1;

    /// <summary>How often a full depot may swap in a film.</summary>
    public static readonly TimeSpan FilmSwapEvery = TimeSpan.FromDays(1);

    /// <summary>How often a full depot may swap in a series.</summary>
    public static readonly TimeSpan SeriesSwapEvery = TimeSpan.FromDays(30);

    /// <summary>
    /// Plans one run.
    /// </summary>
    /// <param name="titles">Every title the manager may place.</param>
    /// <param name="depots">Every known holder.</param>
    /// <param name="holdersPerTitle">How many depots should hold each title, at least 1.</param>
    /// <param name="nowUtc">The current time, which also picks the month's random order.</param>
    /// <returns>The fills, the drops, and which fills are swaps.</returns>
    public static DepotPlan Plan(IReadOnlyList<PlanTitle> titles, IReadOnlyList<PlanDepot> depots, int holdersPerTitle, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(titles);
        ArgumentNullException.ThrowIfNull(depots);
        ArgumentOutOfRangeException.ThrowIfLessThan(holdersPerTitle, 1);

        var month = nowUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var scored = titles.Select(t => (Title: t, Score: Score(t, month))).OrderByDescending(x => x.Score).ThenBy(x => x.Title.TitleId, StringComparer.Ordinal).ToList();
        var byId = scored.ToDictionary(x => x.Title.TitleId, StringComparer.Ordinal);
        var holds = depots.ToDictionary(d => d.DepotId, d => new HashSet<string>(d.Held.Where(byId.ContainsKey), StringComparer.Ordinal), StringComparer.Ordinal);
        var used = depots.ToDictionary(d => d.DepotId, d => Math.Max(d.UsedBytes, holds[d.DepotId].Sum(id => byId[id].Title.Bytes)), StringComparer.Ordinal);
        var fills = new List<(string, string)>();
        var drops = new List<(string, string)>();
        var swaps = new List<(string, string)>();
        var swapOuts = new List<(string DepotId, string OutTitleId, string InTitleId)>();

        int Holders(string titleId) => holds.Values.Count(h => h.Contains(titleId)) + byId[titleId].Title.HeldElsewhere;

        // A depot fills only titles it links itself, since it fills from its own link rows.
        static bool CanFill(PlanDepot depot, string titleId) => depot.CanFill?.Contains(titleId) != false;

        // Titles that are no longer offered go first, since nothing can serve them.
        foreach (var depot in depots)
        {
            foreach (var gone in depot.Held.Where(id => !byId.ContainsKey(id) && !depot.Playing.Contains(id)))
            {
                drops.Add((depot.DepotId, gone));
            }
        }

        // Fill empty room in rounds: every title gets a first holder before any gets a second.
        for (var round = 1; round <= holdersPerTitle; round++)
        {
            foreach (var (title, _) in scored)
            {
                if (Holders(title.TitleId) >= round)
                {
                    continue;
                }

                var target = Rendezvous(depots, title.TitleId)
                    .FirstOrDefault(d => CanFill(d, title.TitleId) && !holds[d.DepotId].Contains(title.TitleId) && d.PoolBytes - used[d.DepotId] >= title.Bytes);
                if (target is null)
                {
                    continue;
                }

                holds[target.DepotId].Add(title.TitleId);
                used[target.DepotId] += title.Bytes;
                fills.Add((target.DepotId, title.TitleId));
            }
        }

        // Once full, swap slowly: the best title nobody holds replaces the depot's worst, within the swap limits.
        foreach (var depot in depots)
        {
            var filmOk = depot.LastFilmSwapUtc is not { } f || nowUtc - f >= FilmSwapEvery;
            var seriesOk = depot.LastSeriesSwapUtc is not { } s || nowUtc - s >= SeriesSwapEvery;
            foreach (var candidate in scored.Where(x => Holders(x.Title.TitleId) == 0 && CanFill(depot, x.Title.TitleId)))
            {
                var isSeries = candidate.Title.IsSeries;
                if ((isSeries && !seriesOk) || (!isSeries && !filmOk))
                {
                    continue;
                }

                var worst = holds[depot.DepotId]
                    .Where(id => !depot.Playing.Contains(id) && byId[id].Title.IsSeries == isSeries)
                    .Select(id => byId[id])
                    .OrderBy(x => x.Score)
                    .FirstOrDefault();
                if (worst.Title is null || worst.Score >= candidate.Score)
                {
                    continue;
                }

                if (depot.PoolBytes - used[depot.DepotId] + worst.Title.Bytes < candidate.Title.Bytes)
                {
                    continue;
                }

                holds[depot.DepotId].Remove(worst.Title.TitleId);
                used[depot.DepotId] -= worst.Title.Bytes;
                drops.Add((depot.DepotId, worst.Title.TitleId));
                holds[depot.DepotId].Add(candidate.Title.TitleId);
                used[depot.DepotId] += candidate.Title.Bytes;
                fills.Add((depot.DepotId, candidate.Title.TitleId));
                swaps.Add((depot.DepotId, candidate.Title.TitleId));
                swapOuts.Add((depot.DepotId, worst.Title.TitleId, candidate.Title.TitleId));
                if (isSeries)
                {
                    seriesOk = false;
                }
                else
                {
                    filmOk = false;
                }
            }
        }

        // A title held by more depots than wanted lets go from the one lowest in its rendezvous order.
        foreach (var (title, _) in scored)
        {
            while (Holders(title.TitleId) > holdersPerTitle)
            {
                var lowest = Rendezvous(depots, title.TitleId).Reverse()
                    .FirstOrDefault(d => holds[d.DepotId].Contains(title.TitleId) && !d.Playing.Contains(title.TitleId));
                if (lowest is null)
                {
                    break;
                }

                holds[lowest.DepotId].Remove(title.TitleId);
                drops.Add((lowest.DepotId, title.TitleId));
                fills.Remove((lowest.DepotId, title.TitleId));
                swaps.Remove((lowest.DepotId, title.TitleId));
                swapOuts.RemoveAll(s => s.DepotId == lowest.DepotId && s.InTitleId == title.TitleId);
            }
        }

        return new DepotPlan(fills, drops.Distinct().ToList(), swaps, swapOuts);
    }

    /// <summary>
    /// Scores a title for a month.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="month">The month, as yyyy-MM, which reshuffles the random part.</param>
    /// <returns>The score, from 0 to 1.</returns>
    public static double Score(PlanTitle title, string month)
    {
        ArgumentNullException.ThrowIfNull(title);
        return (NewWeight * Math.Clamp(title.New, 0, 1)) + (WatchingWeight * Math.Clamp(title.Watching, 0, 1)) + (RandomWeight * Unit(month + "|" + title.TitleId));
    }

    /// <summary>
    /// Orders depots for a title by weighted rendezvous hashing, so each title has its own stable order and bigger depots come first more often.
    /// </summary>
    /// <param name="depots">The depots.</param>
    /// <param name="titleId">The title.</param>
    /// <returns>The depots, the title's first choice first.</returns>
    public static IEnumerable<PlanDepot> Rendezvous(IEnumerable<PlanDepot> depots, string titleId)
    {
        ArgumentNullException.ThrowIfNull(depots);
        return depots
            .Select(d => (Depot: d, Weight: Math.Max(1.0, d.PoolBytes / 1e9) / -Math.Log(Unit(d.DepotId + "|" + titleId))))
            .OrderByDescending(x => x.Weight)
            .ThenBy(x => x.Depot.DepotId, StringComparer.Ordinal)
            .Select(x => x.Depot);
    }

    private static double Unit(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var value = BinaryPrimitives.ReadUInt64BigEndian(hash) >> 11;
        return (value + 0.5) / (1UL << 53);
    }
}
