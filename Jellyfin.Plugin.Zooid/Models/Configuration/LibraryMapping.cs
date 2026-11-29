using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// Pairs a library on a source with the library on this server it fills.
/// </summary>
public class LibraryMapping
{
    /// <summary>
    /// Gets or sets the library's ID on the source.
    /// </summary>
    public string SourceLibraryId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the library's name on the source, for display.
    /// </summary>
    public string SourceLibraryName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the library's first folder on the source that this mapping takes.
    /// </summary>
    public string SourceRootPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets every folder of the library on the source, as the editor or the last scan read them, the first one
    /// first. Empty or null knows only <see cref="SourceRootPath"/>.
    /// </summary>
    public List<string>? SourceFolders { get; set; }

    /// <summary>
    /// Gets or sets the folders of the library on the source that this mapping leaves out. Every other folder is taken,
    /// so a folder the source adds later is taken too.
    /// </summary>
    public List<string>? ExcludedSourceFolders { get; set; }

    /// <summary>
    /// Gets or sets the library's ID on this server.
    /// </summary>
    public string LocalLibraryId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the library's name on this server, for display.
    /// </summary>
    public string LocalLibraryName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the root folder files are stored under on this server.
    /// </summary>
    public string LocalRootPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether this library mapping takes part in syncing.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the Library filter mode, which allows everything, only the listed items, or all but the listed items.
    /// </summary>
    public LibraryFilterMode FilterMode { get; set; } = LibraryFilterMode.AllowAll;

    /// <summary>
    /// Gets or sets the items a Whitelist or Blacklist lists. Listing a series covers every episode under its path.
    /// </summary>
    public List<FilteredItem> FilteredItems { get; set; } = new();

    /// <summary>
    /// Gets or sets the Storage, a full Copy or a Link that streams from the source.
    /// </summary>
    public ContentSync.StorageMode StorageMode { get; set; } = ContentSync.StorageMode.Copy;

    /// <summary>
    /// Gets or sets a value indicating whether this library's links are kept out of the link cache.
    /// </summary>
    public bool ExcludeFromLinkCache { get; set; }

    /// <summary>
    /// Gets or sets the shows and films a Link library holds as permanent copies, per <see cref="Services.Links.AlwaysKeep"/>.
    /// </summary>
    public List<FilteredItem>? PermanentItems { get; set; }

    /// <summary>
    /// Gets or sets more paths on this server the library is split across, after <see cref="LocalRootPath"/>. Empty means no split.
    /// </summary>
    public List<string>? SplitRootPaths { get; set; }

    /// <summary>
    /// Gets or sets how a split picks the path for a new title folder.
    /// </summary>
    public ContentSync.SplitRule SplitRule { get; set; } = ContentSync.SplitRule.Balanced;

    /// <summary>
    /// Gets or sets which versions of a title the mapping keeps when connections offer different files.
    /// </summary>
    public ContentSync.VersionRule VersionRule { get; set; } = ContentSync.VersionRule.HighestQuality;

    /// <summary>
    /// Gets or sets how many versions of a title the mapping keeps side by side. 0 keeps them as they came.
    /// </summary>
    public int VersionsPerTitle { get; set; }

    /// <summary>
    /// Gets every folder on the source this mapping takes, the first one first. These are the library's folders less the
    /// ones it leaves out. A file's path here is its path under whichever of them holds it.
    /// </summary>
    /// <returns>The folders.</returns>
    public IReadOnlyList<string> SourceRoots()
        => KnownFolders().Where(root => !IsExcluded(root)).ToList();

    /// <summary>
    /// Takes the library's folders as the source lists them now, and moves <see cref="SourceRootPath"/> to the first
    /// folder still taken.
    /// </summary>
    /// <param name="folders">The library's folders on the source, the first one first.</param>
    /// <returns><c>true</c> when the folders or the main folder changed.</returns>
    public bool LearnSourceFolders(IEnumerable<string>? folders) => LearnSourceFolders(folders, out _);

    /// <summary>
    /// Takes the library's folders as the source lists them now, and moves <see cref="SourceRootPath"/> to the first
    /// folder still taken. A folder the source added is taken, unless the mapping leaves out every folder it knew, which
    /// leaves the new one out too.
    /// </summary>
    /// <param name="folders">The library's folders on the source, the first one first.</param>
    /// <param name="taken">The folders the source added that the mapping now takes, empty the first time the folders are read.</param>
    /// <returns><c>true</c> when the folders or the main folder changed.</returns>
    public bool LearnSourceFolders(IEnumerable<string>? folders, out IReadOnlyList<string> taken)
    {
        taken = System.Array.Empty<string>();
        var learned = Clean(folders);
        if (learned.Count == 0)
        {
            return false;
        }

        var known = SourceFolders is { Count: > 0 } ? Clean(SourceFolders) : new List<string>();
        var added = learned.Where(folder => !known.Contains(folder, System.StringComparer.OrdinalIgnoreCase)).ToList();
        if (known.Count > 0 && added.Count > 0)
        {
            if (known.All(IsExcluded))
            {
                ExcludedSourceFolders = Clean((ExcludedSourceFolders ?? new List<string>()).Concat(added));
            }
            else
            {
                taken = added.Where(folder => !IsExcluded(folder)).ToList();
            }
        }

        var before = SourceRootPath;
        var changed = SourceFolders is null || !SourceFolders.SequenceEqual(learned, System.StringComparer.Ordinal);
        SourceFolders = learned;
        SourceRootPath = FirstRoot() ?? SourceRootPath;
        return changed || !string.Equals(before, SourceRootPath, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// Trims and dedupes the library's folders and the ones left out, and moves <see cref="SourceRootPath"/> to the first
    /// folder still taken.
    /// </summary>
    public void SanitizeSourceFolders()
    {
        var known = Clean(SourceFolders);
        SourceFolders = known.Count > 0 ? known : null;
        var excluded = Clean(ExcludedSourceFolders);
        ExcludedSourceFolders = excluded.Count > 0 ? excluded : null;
        SourceRootPath = FirstRoot() ?? SourceRootPath?.Trim() ?? string.Empty;
    }

    /// <summary>
    /// Gets the folder on the source that holds a path, the deepest when folders nest, or <see cref="SourceRootPath"/>
    /// when none holds it.
    /// </summary>
    /// <param name="sourcePath">A path on the source.</param>
    /// <returns>The folder.</returns>
    public string SourceRootFor(string? sourcePath)
    {
        if (!string.IsNullOrEmpty(sourcePath))
        {
            var holder = SourceRoots().Where(root => Holds(root, sourcePath)).OrderByDescending(root => root.Length).FirstOrDefault();
            if (holder is not null)
            {
                return holder;
            }
        }

        return SourceRootPath ?? string.Empty;
    }

    /// <summary>
    /// Says whether a folder on the source this mapping takes holds a path. A path inside a folder left out is not held,
    /// even when a taken folder around it holds it.
    /// </summary>
    /// <param name="sourcePath">A path on the source.</param>
    /// <returns><c>true</c> when a taken folder holds it.</returns>
    public bool HoldsSourcePath(string? sourcePath)
    {
        if (string.IsNullOrEmpty(sourcePath))
        {
            return false;
        }

        var holder = KnownFolders().Where(root => Holds(root, sourcePath)).OrderByDescending(root => root.Length).FirstOrDefault();
        return holder is not null && !IsExcluded(holder);
    }

    // The library's folders, or the main folder alone when they were never read.
    private List<string> KnownFolders()
        => Clean(SourceFolders is { Count: > 0 } ? SourceFolders : new List<string> { SourceRootPath });

    private string? FirstRoot()
    {
        var roots = SourceRoots();
        return roots.Count > 0 ? roots[0] : null;
    }

    private bool IsExcluded(string root)
        => ExcludedSourceFolders?.Any(folder => string.Equals(folder?.Trim(), root, System.StringComparison.OrdinalIgnoreCase)) == true;

    // The source's folders are its own paths, so they are only trimmed and deduped.
    private static List<string> Clean(IEnumerable<string?>? folders)
    {
        var clean = new List<string>();
        foreach (var folder in folders ?? Enumerable.Empty<string?>())
        {
            var trimmed = folder?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !clean.Contains(trimmed, System.StringComparer.OrdinalIgnoreCase))
            {
                clean.Add(trimmed);
            }
        }

        return clean;
    }

    // A folder holds a path when the path starts with it and a separator, in either kind of separator and any case.
    private static bool Holds(string root, string path)
        => PathUtilities.RelativeTo(root, path, System.StringComparison.OrdinalIgnoreCase) is not null;

    /// <summary>
    /// Gets every path on this server the library fills, the main one first.
    /// </summary>
    /// <returns>The paths.</returns>
    public IReadOnlyList<string> LocalRoots()
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(LocalRootPath))
        {
            roots.Add(LocalRootPath);
        }

        foreach (var extra in SplitRootPaths ?? new List<string>())
        {
            if (!string.IsNullOrWhiteSpace(extra) && !roots.Contains(extra))
            {
                roots.Add(extra);
            }
        }

        return roots;
    }
}
