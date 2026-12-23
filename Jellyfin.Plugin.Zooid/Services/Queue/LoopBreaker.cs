using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Stops announcing an object that keeps changing right after applies, which looks like two servers sending one echo back and forth.
/// </summary>
public static class LoopBreaker
{
    /// <summary>The most announcements of one object within the window.</summary>
    public const int Limit = 10;

    /// <summary>The window announcements are counted over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private static readonly ExpiringMap<string, Queue<DateTime>> Announced = new(100_000, Window, comparer: StringComparer.Ordinal);

    /// <summary>Counts an announcement of an object and says whether it is one too many.</summary>
    /// <param name="kind">The sync type of the object.</param>
    /// <param name="localKey">This server's key for the object.</param>
    /// <param name="utcNow">The time the announcement is counted at.</param>
    /// <returns><c>true</c> when the object was announced too often and this one is held back.</returns>
    public static bool Trips(HintKind kind, string localKey, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(localKey);
        var trips = false;
        Announced.Update(HintProtocol.GuardKey(kind, localKey), (_, known) =>
        {
            var times = known ?? new Queue<DateTime>();
            while (times.Count > 0 && utcNow - times.Peek() > Window)
            {
                times.Dequeue();
            }

            trips = times.Count >= Limit;
            if (!trips)
            {
                times.Enqueue(utcNow);
            }

            return times;
        });

        return trips;
    }

    /// <summary>Forgets every count.</summary>
    public static void Reset() => Announced.Clear();
}
