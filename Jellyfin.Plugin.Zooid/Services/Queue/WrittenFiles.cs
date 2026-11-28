using System;
using System.Collections.Concurrent;
using System.Linq;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Remembers the files this server wrote or removed while syncing content, so the change observer stays quiet about them
/// and a removal Zooid made is never taken for one a user made by hand.
/// Jellyfin picks such a file up outside any apply guard, and it would be announced to every peer as a new file.
/// </summary>
public static class WrittenFiles
{
    private static readonly TimeSpan Remembered = TimeSpan.FromDays(1);
    private static readonly ConcurrentDictionary<string, DateTime> Paths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTime> Removed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes that a file was written by a sync.</summary>
    /// <param name="path">The file's local path.</param>
    public static void Mark(string? path) => Remember(Paths, path);

    /// <summary>Notes that a sync removed a file or moved it away, which also counts as a file it wrote.</summary>
    /// <param name="path">The file's local path before it went.</param>
    public static void MarkRemoved(string? path)
    {
        Remember(Paths, path);
        Remember(Removed, path);
    }

    /// <summary>Whether a file was written or removed by a sync within the last day.</summary>
    /// <param name="path">The file's local path.</param>
    /// <returns><c>true</c> when it was.</returns>
    public static bool WasWritten(string? path) => Seen(Paths, path);

    /// <summary>Whether a sync removed a file or moved it away within the last day.</summary>
    /// <param name="path">The file's local path.</param>
    /// <returns><c>true</c> when it did.</returns>
    public static bool WasRemoved(string? path) => Seen(Removed, path);

    private static void Remember(ConcurrentDictionary<string, DateTime> paths, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var now = DateTime.UtcNow;
        paths[Normalize(path)] = now;
        if (paths.Count > 5000)
        {
            foreach (var old in paths.Where(p => now - p.Value > Remembered).Select(p => p.Key).ToList())
            {
                paths.TryRemove(old, out _);
            }
        }
    }

    private static bool Seen(ConcurrentDictionary<string, DateTime> paths, string? path)
        => !string.IsNullOrEmpty(path)
           && paths.TryGetValue(Normalize(path), out var at)
           && DateTime.UtcNow - at < Remembered;

    /// <summary>Writes a path with forward slashes so both separators compare equal.</summary>
    private static string Normalize(string path) => path.Replace('\\', '/');
}
