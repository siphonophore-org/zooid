using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.ContentSync;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Picks the path a title folder goes on when a library is split across several, and decides when a folder that outgrew its path moves.
/// A title folder is never split: every file of a show or film stays on one path.
/// </summary>
public static class PathPlacement
{
    /// <summary>The share of a folder's size a target path must have spare, beyond the folder itself, for a move.</summary>
    public const double MoveMargin = 0.10;

    /// <summary>How long a folder that moved must wait before it may move again.</summary>
    public static readonly TimeSpan MoveCooldown = TimeSpan.FromDays(30);

    private static readonly System.Buffers.SearchValues<char> Separators = System.Buffers.SearchValues.Create("/\\");

    /// <summary>
    /// Picks the path for a new title folder.
    /// </summary>
    /// <param name="rule">The split rule.</param>
    /// <param name="paths">The split's paths, in their order, with their room.</param>
    /// <param name="incomingBytes">The size of the folder's first files.</param>
    /// <returns>The path, or null when no path has room, which means the title waits as No room.</returns>
    public static string? PickNew(SplitRule rule, IReadOnlyList<PathRoom> paths, long incomingBytes)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var fits = paths.Where(p => p.FreeBytes >= incomingBytes).ToList();
        if (fits.Count == 0)
        {
            return null;
        }

        return rule == SplitRule.FillInOrder
            ? fits[0].Path
            : fits.OrderBy(p => p.Fullness).ThenBy(p => paths.ToList().IndexOf(p)).First().Path;
    }

    /// <summary>
    /// Decides where a title folder goes when its next file will not fit its path.
    /// </summary>
    /// <param name="current">The path the folder is on.</param>
    /// <param name="paths">The split's paths, in their order, with their room.</param>
    /// <param name="folderBytes">The folder's size now.</param>
    /// <param name="incomingBytes">The size of the file that will not fit.</param>
    /// <param name="lastMovedUtc">When the folder last moved, or null.</param>
    /// <param name="movedTodayOnTarget">The paths that already took a moved folder today.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <returns>The path to move to, or null when the folder must wait as No room.</returns>
    public static string? PickMove(
        string current,
        IReadOnlyList<PathRoom> paths,
        long folderBytes,
        long incomingBytes,
        DateTime? lastMovedUtc,
        IReadOnlySet<string> movedTodayOnTarget,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(movedTodayOnTarget);
        if (lastMovedUtc is { } moved && nowUtc - moved < MoveCooldown)
        {
            return null;
        }

        var needed = folderBytes + incomingBytes + (long)Math.Ceiling(folderBytes * MoveMargin);
        return paths
            .Where(p => !string.Equals(p.Path, current, StringComparison.Ordinal) && p.FreeBytes >= needed && !movedTodayOnTarget.Contains(p.Path))
            .OrderBy(p => p.Fullness)
            .Select(p => p.Path)
            .FirstOrDefault();
    }

    /// <summary>
    /// Gets the title folder a file belongs to: the first folder under the mapped path.
    /// </summary>
    /// <param name="mappedRoot">The mapped path.</param>
    /// <param name="filePath">The file's path under it.</param>
    /// <returns>The title folder's name, or null when the file sits right in the mapped path or outside it.</returns>
    public static string? TitleFolder(string mappedRoot, string filePath)
    {
        ArgumentNullException.ThrowIfNull(mappedRoot);
        ArgumentNullException.ThrowIfNull(filePath);
        var root = mappedRoot.TrimEnd('/', '\\');
        if (filePath.Length <= root.Length + 1 || !filePath.StartsWith(root, StringComparison.Ordinal) || (filePath[root.Length] != '/' && filePath[root.Length] != '\\'))
        {
            return null;
        }

        var rest = filePath[(root.Length + 1)..];
        var cut = rest.AsSpan().IndexOfAny(Separators);
        return cut <= 0 ? null : rest[..cut];
    }
}
