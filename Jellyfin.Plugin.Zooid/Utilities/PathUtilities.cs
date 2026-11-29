using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// Translates source paths to local ones, finds where a path sits under a folder, and matches paths against a Library filter.
/// </summary>
public static class PathUtilities
{
    /// <summary>The separators of both Windows and Unix paths.</summary>
    private static readonly char[] PathSeparators = { '/', '\\' };

    /// <summary>
    /// Writes a path with forward slashes so both separators compare equal.
    /// </summary>
    /// <param name="path">The path to write.</param>
    /// <returns>The path with every backslash turned into a forward slash.</returns>
    public static string ForwardSlashes(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Replace('\\', '/');
    }

    /// <summary>
    /// Gets the part of a path below a folder, with either separator in either string.
    /// The path must continue past the folder with a separator, so <c>/media/Movies 4K</c> is not below <c>/media/Movies</c>.
    /// </summary>
    /// <param name="root">The folder the path may sit below.</param>
    /// <param name="path">The path to place.</param>
    /// <param name="comparison">How the folder's name is matched, which differs between a source path and a path on this server.</param>
    /// <returns>The rest of the path after the folder and its separator, with forward slashes, or null when the path is not below the folder.</returns>
    public static string? RelativeTo(string root, string path, StringComparison comparison)
    {
        var folder = ForwardSlashes(root).TrimEnd('/') + "/";
        var normal = ForwardSlashes(path);
        return normal.StartsWith(folder, comparison) ? normal[folder.Length..] : null;
    }

    /// <summary>
    /// Maps a path on the source to the matching path under the local root folder, dropping any traversal segments.
    /// A path outside <paramref name="sourceRoot"/> maps to <paramref name="localRoot"/> plus the file name.
    /// </summary>
    /// <param name="sourcePath">The file's path on the source.</param>
    /// <param name="sourceRoot">The library's root folder on the source.</param>
    /// <param name="localRoot">The library's root folder on this server.</param>
    /// <returns>The path under the local root.</returns>
    public static string TranslatePath(string sourcePath, string sourceRoot, string localRoot)
    {
        if (string.IsNullOrEmpty(sourcePath))
        {
            return localRoot;
        }

        ArgumentNullException.ThrowIfNull(sourceRoot);
        ArgumentNullException.ThrowIfNull(localRoot);

        sourceRoot = sourceRoot.TrimEnd(PathSeparators);
        localRoot = localRoot.TrimEnd(PathSeparators);

        if (StartsWithRootSegment(sourcePath, sourceRoot))
        {
            var relativePath = sourcePath.Substring(sourceRoot.Length).TrimStart(PathSeparators);

            var pathParts = relativePath.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (pathParts.Length > 0)
            {
                var result = localRoot;
                foreach (var part in pathParts)
                {
                    // A source path is untrusted, so traversal segments are dropped.
                    if (part == ".." || part == ".")
                    {
                        continue;
                    }

                    result = Path.Combine(result, part);
                }

                var normalizedResult = Path.GetFullPath(result);
                var normalizedRoot = Path.GetFullPath(localRoot + Path.DirectorySeparatorChar);

                // A result that still escapes the root folder falls back to the file name.
                if (!normalizedResult.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(normalizedResult, Path.GetFullPath(localRoot), StringComparison.OrdinalIgnoreCase))
                {
                    return CombineWithLastPart(localRoot, sourcePath);
                }

                return result;
            }

            return localRoot;
        }

        return CombineWithLastPart(localRoot, sourcePath);
    }

    /// <summary>
    /// Joins the local root folder and the last part of a source path. A last part that names no file leaves the root itself.
    /// </summary>
    private static string CombineWithLastPart(string localRoot, string sourcePath)
    {
        var parts = sourcePath.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
        var last = parts.Length > 0 ? parts[^1] : string.Empty;
        return last.Length == 0 || last is "." or ".." ? localRoot : Path.Combine(localRoot, last);
    }

    /// <summary>
    /// Whether <paramref name="path"/> lies under <paramref name="root"/> on a segment boundary, so <c>/media/Movies 4K</c> is not under <c>/media/Movies</c>.
    /// An empty root matches everything.
    /// </summary>
    private static bool StartsWithRootSegment(string path, string root)
    {
        if (root.Length == 0)
        {
            return true;
        }

        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return path.Length == root.Length
            || path[root.Length] == '/'
            || path[root.Length] == '\\';
    }

    /// <summary>
    /// Whether the Library filter leaves an item out. A Whitelist skips what it does not list, and a Blacklist skips what it lists.
    /// </summary>
    /// <param name="sourcePath">The item's path on the source.</param>
    /// <param name="sourceRootPath">The library's root folder on the source.</param>
    /// <param name="filterMode">The Library filter mode.</param>
    /// <param name="filteredItems">The paths the Library filter lists, or null.</param>
    /// <returns><c>true</c> when the item is skipped.</returns>
    public static bool IsItemFiltered(
        string sourcePath,
        string sourceRootPath,
        LibraryFilterMode filterMode,
        List<FilteredItem>? filteredItems)
    {
        if (filterMode == LibraryFilterMode.AllowAll || filteredItems == null || filteredItems.Count == 0)
        {
            return false;
        }

        // An item with no path matches no list, so only a Whitelist skips it.
        if (string.IsNullOrEmpty(sourcePath))
        {
            return filterMode == LibraryFilterMode.Whitelist;
        }

        ArgumentNullException.ThrowIfNull(sourceRootPath);

        var normalizedSourcePath = ForwardSlashes(sourcePath).TrimEnd('/');
        var normalizedRoot = ForwardSlashes(sourceRootPath.TrimEnd(PathSeparators));

        bool matchesAny = false;
        foreach (var fi in filteredItems)
        {
            if (string.IsNullOrEmpty(fi.Path))
            {
                continue;
            }

            var normalizedFilterPath = ForwardSlashes(fi.Path).TrimEnd('/');

            var fullFilterPrefix = normalizedFilterPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                ? normalizedFilterPath
                : normalizedRoot + "/" + normalizedFilterPath.TrimStart('/');

            // The match must end on a segment, so "Foo" never matches "Foobar".
            if (normalizedSourcePath.StartsWith(fullFilterPrefix, StringComparison.OrdinalIgnoreCase)
                && (normalizedSourcePath.Length == fullFilterPrefix.Length
                    || normalizedSourcePath[fullFilterPrefix.Length] == '/'))
            {
                matchesAny = true;
                break;
            }
        }

        return filterMode switch
        {
            LibraryFilterMode.Whitelist => !matchesAny,
            LibraryFilterMode.Blacklist => matchesAny,
            _ => false
        };
    }
}
