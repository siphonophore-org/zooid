using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.ContentSync;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Decides which versions of a title a path keeps. A held file is replaced only by one strictly better,
/// never while it plays, never when a user changed it, and never within a week of arriving, so two servers cannot trade back and forth.
/// </summary>
public static class VersionChooser
{
    /// <summary>How long a version stays before it may be replaced.</summary>
    public static readonly TimeSpan MinimumStay = TimeSpan.FromDays(7);

    /// <summary>
    /// Chooses the versions to keep.
    /// </summary>
    /// <param name="rule">The path's version rule.</param>
    /// <param name="candidates">Every version held or offered.</param>
    /// <param name="slots">How many versions the path keeps side by side, at least 1.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <returns>The File IDs to keep, best first.</returns>
    public static IReadOnlyList<string> Choose(VersionRule rule, IReadOnlyCollection<VersionCandidate> candidates, int slots, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);

        var eligible = candidates.Where(c => c.Held || !c.CameFromHere).GroupBy(c => c.FileId, StringComparer.Ordinal).Select(g => g.OrderByDescending(c => c.Held).First()).ToList();
        var ranked = eligible.OrderBy(c => c, Comparer(rule)).ToList();

        // Held versions that may not go take their slots first, so a better offer cannot push them out.
        var fixedHeld = ranked.Where(c => c.Held && !MayGo(c, nowUtc)).ToList();
        var chosen = new List<VersionCandidate>(fixedHeld.Take(slots));
        foreach (var candidate in ranked)
        {
            if (chosen.Count >= slots)
            {
                break;
            }

            if (!chosen.Contains(candidate))
            {
                chosen.Add(candidate);
            }
        }

        return chosen.OrderBy(c => c, Comparer(rule)).Select(c => c.FileId).ToList();
    }

    /// <summary>
    /// Checks whether a held version may be replaced now.
    /// </summary>
    /// <param name="held">The held version.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <returns><c>true</c> when it is not playing, not changed by a user, and has stayed long enough.</returns>
    public static bool MayGo(VersionCandidate held, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(held);
        return !held.Playing && !held.HandEdited && (held.HeldSinceUtc is not { } since || nowUtc - since >= MinimumStay);
    }

    /// <summary>
    /// Gets the order a rule ranks versions in, best first. A tie keeps the held version.
    /// </summary>
    /// <param name="rule">The rule.</param>
    /// <returns>The comparer.</returns>
    public static IComparer<VersionCandidate> Comparer(VersionRule rule) => Comparer<VersionCandidate>.Create((a, b) =>
    {
        var byRule = rule switch
        {
            VersionRule.HighestQuality => CompareQuality(a, b),
            VersionRule.Smallest => a.Size.CompareTo(b.Size),
            VersionRule.Newest => b.AddedAtOriginUtc.CompareTo(a.AddedAtOriginUtc),
            VersionRule.Ranked => a.OriginRank.CompareTo(b.OriginRank),
            VersionRule.KeepWhatIHave => 0,
            _ => 0,
        };
        if (byRule != 0)
        {
            return byRule;
        }

        // The held version wins a tie, then the earliest held, then the File ID so the order never wavers.
        var held = b.Held.CompareTo(a.Held);
        if (held != 0)
        {
            return held;
        }

        var since = Nullable.Compare(a.HeldSinceUtc, b.HeldSinceUtc);
        if (since != 0)
        {
            return since;
        }

        var arrived = a.AddedAtOriginUtc.CompareTo(b.AddedAtOriginUtc);
        return arrived != 0 ? arrived : string.CompareOrdinal(a.FileId, b.FileId);
    });

    /// <summary>
    /// Puts a bitrate in a band 20% wide, so near-identical encodes compare equal and the order stays consistent.
    /// </summary>
    /// <param name="bitrate">The bitrate in bits per second.</param>
    /// <returns>The band, 0 for unknown.</returns>
    public static int BitrateBand(long bitrate) => bitrate <= 0 ? 0 : (int)Math.Floor(Math.Log(bitrate) / Math.Log(1.2));

    private static int CompareQuality(VersionCandidate a, VersionCandidate b)
    {
        var qa = a.Quality;
        var qb = b.Quality;
        var height = qb.Height.CompareTo(qa.Height);
        if (height != 0)
        {
            return height;
        }

        var hdr = qb.Hdr.CompareTo(qa.Hdr);
        if (hdr != 0)
        {
            return hdr;
        }

        var bitrate = BitrateBand(qb.VideoBitrate).CompareTo(BitrateBand(qa.VideoBitrate));
        if (bitrate != 0)
        {
            return bitrate;
        }

        var channels = qb.AudioChannels.CompareTo(qa.AudioChannels);
        if (channels != 0)
        {
            return channels;
        }

        var lossless = qb.LosslessAudio.CompareTo(qa.LosslessAudio);
        return lossless != 0 ? lossless : a.OriginRank.CompareTo(b.OriginRank);
    }
}
