using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Finds the mapping a hint travels through, by local roots when sending and by source roots when receiving.
/// These are the mappings the scan uses, so a hint and a scan land on the same local object.
/// </summary>
public static class HintMapping
{
    /// <summary>Finds the enabled library mapping whose local root holds a local path, on the sending side.</summary>
    /// <param name="peer">The server entry whose library mappings are searched.</param>
    /// <param name="localPath">The local path a root must hold.</param>
    /// <returns>The mapping, or null.</returns>
    public static LibraryMapping? FindByLocalPath(SourceServer peer, string? localPath)
    {
        ArgumentNullException.ThrowIfNull(peer);
        return string.IsNullOrEmpty(localPath)
            ? null
            : MostSpecific(peer.GetEnabledLibraryMappings().Where(m => IsUnder(localPath, m.LocalRootPath)), m => m.LocalRootPath);
    }

    /// <summary>Whether a change at a local path goes to a peer: the path is in a library offered to it, or under a mapping it fills here.</summary>
    /// <param name="peer">The server entry of the peer.</param>
    /// <param name="localPath">The changed object's local path.</param>
    /// <param name="libraries">This server's libraries.</param>
    /// <returns><c>true</c> when the peer may hear of the change.</returns>
    public static bool Sends(SourceServer peer, string? localPath, IEnumerable<VirtualFolderInfo> libraries)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(libraries);
        if (string.IsNullOrEmpty(localPath))
        {
            return false;
        }

        if (FindByLocalPath(peer, localPath) is not null)
        {
            return true;
        }

        var offered = peer.OfferedLibraryIds.Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();
        return offered.Count > 0 && libraries.Any(l => Guid.TryParse(l.ItemId, out var id) && offered.Contains(id) && (l.Locations ?? Array.Empty<string>()).Any(root => IsUnder(localPath, root)));
    }

    /// <summary>Finds the enabled library mapping whose source root holds a path on the origin, on the receiving side.</summary>
    /// <param name="origin">The server entry of the origin, whose library mappings are searched.</param>
    /// <param name="originPath">The path on the origin.</param>
    /// <returns>The mapping, or null.</returns>
    public static LibraryMapping? FindBySourcePath(SourceServer origin, string? originPath)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return string.IsNullOrEmpty(originPath)
            ? null
            : MostSpecific(origin.GetEnabledLibraryMappings().Where(m => m.SourceRoots().Any(root => IsUnder(originPath, root))), m => m.SourceRootFor(originPath));
    }

    /// <summary>Whether a path lies under a root, with either separator and in any case.</summary>
    /// <param name="path">The path to test.</param>
    /// <param name="root">The root folder it may lie under.</param>
    /// <returns><c>true</c> when the path is the root or inside it.</returns>
    public static bool IsUnder(string path, string? root)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))
        {
            return false;
        }

        var normalPath = Normalize(path);
        var normalRoot = Normalize(root).TrimEnd('/');
        if (normalRoot.Length == 0)
        {
            return false;
        }

        return normalPath.Equals(normalRoot, StringComparison.OrdinalIgnoreCase)
            || normalPath.StartsWith(normalRoot + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Picks the mapping with the deepest root, since mappings can overlap and the deepest is the one meant.</summary>
    private static LibraryMapping? MostSpecific(IEnumerable<LibraryMapping> matches, Func<LibraryMapping, string?> rootOf)
        => matches.OrderByDescending(m => Normalize(rootOf(m) ?? string.Empty).TrimEnd('/').Length).FirstOrDefault();

    /// <summary>Writes a path with forward slashes so both separators compare equal.</summary>
    private static string Normalize(string path) => path.Replace(Path.DirectorySeparatorChar, '/').Replace('\\', '/');
}
