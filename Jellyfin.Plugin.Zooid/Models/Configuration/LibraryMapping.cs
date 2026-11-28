using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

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
    /// Gets or sets every folder of the library on the source that this mapping takes, the first one first. Empty or
    /// null takes only <see cref="SourceRootPath"/>. A file's path here is its path under whichever of them holds it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SourceRootPaths { get; set; }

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
    /// It is left out of JSON while it is Copy, so a mapping without links keeps the hash it always had.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ContentSync.StorageMode StorageMode { get; set; } = ContentSync.StorageMode.Copy;

    /// <summary>
    /// Gets or sets a value indicating whether this library's links are kept out of the link cache.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExcludeFromLinkCache { get; set; }

    /// <summary>
    /// Gets or sets the shows and films a Link library holds as permanent copies, per <see cref="Services.Links.AlwaysKeep"/>.
    /// It is left out of JSON while empty, so a mapping that picked nothing keeps the hash it always had.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FilteredItem>? PermanentItems { get; set; }

    /// <summary>
    /// Gets or sets more paths on this server the library is split across, after <see cref="LocalRootPath"/>. Empty means no split.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SplitRootPaths { get; set; }

    /// <summary>
    /// Gets or sets how a split picks the path for a new title folder.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ContentSync.SplitRule SplitRule { get; set; } = ContentSync.SplitRule.Balanced;

    /// <summary>
    /// Gets or sets which versions of a title the mapping keeps when connections offer different files.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ContentSync.VersionRule VersionRule { get; set; } = ContentSync.VersionRule.HighestQuality;

    /// <summary>
    /// Gets or sets how many versions of a title the mapping keeps side by side. 0 keeps them as they came.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int VersionsPerTitle { get; set; }

    /// <summary>
    /// Gets every folder on the source this mapping takes, the first one first.
    /// </summary>
    /// <returns>The folders.</returns>
    public IReadOnlyList<string> SourceRoots()
    {
        var roots = new List<string>();
        foreach (var root in (SourceRootPaths is { Count: > 0 } ? SourceRootPaths : new List<string> { SourceRootPath }))
        {
            if (!string.IsNullOrWhiteSpace(root) && !roots.Contains(root, System.StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(root);
            }
        }

        return roots;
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
    /// Says whether any folder on the source this mapping takes holds a path.
    /// </summary>
    /// <param name="sourcePath">A path on the source.</param>
    /// <returns><c>true</c> when a folder holds it.</returns>
    public bool HoldsSourcePath(string? sourcePath)
        => !string.IsNullOrEmpty(sourcePath) && SourceRoots().Any(root => Holds(root, sourcePath));

    // A folder holds a path when the path starts with it and a separator, in either kind of separator and any case.
    private static bool Holds(string root, string path)
    {
        var r = root.Replace('\\', '/').TrimEnd('/') + "/";
        var p = path.Replace('\\', '/');
        return p.StartsWith(r, System.StringComparison.OrdinalIgnoreCase);
    }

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
